using System.Runtime.Loader;

namespace Foam.Analyzers.Tests;

public sealed class PrivateStepConditionTests
{
    private const string Prelude = """
        using Foam;
        using static Foam.Flow;
        using static Shop.Steps;
        namespace Shop;
        public sealed record Project(int Id);
        public sealed class CanWrite;
        public sealed class WriteScope;
        public sealed record Rejected;
        public sealed record Rejected<T>;
        [Step] public sealed partial record Load(Project Value)
        {
            private Project Execute() => Value;
        }
        [Step] public sealed partial record Save([Requires<CanWrite>] Project Project)
        {
            private int Execute() => Project.Id;
        }
        [Step] public sealed partial record Write<T>(IStep<T> Next)
        {
            private IStep<T> Execute() => Provide(Next, new WriteScope());
        }
        """;

    [Theory]
    [InlineData("Load(Project).Then(p => SavePrivate(p))", "FOAM401")]
    [InlineData("from p in Load(Project) where ProveInput(p) from saved in SavePrivate(p) select saved", null)]
    [InlineData(
        "from p in Load(Project) where ProveInput(p) let q = p with { Id = 2 } "
            + "from saved in SavePrivate(q) select saved",
        "FOAM401")]
    [InlineData("Load(Project).Then(p => Check(p).Then(can => can ? SavePrivate(p) : Ok(0)))", null)]
    [InlineData("Load(Project).Then(p => Check(p).Then(can => can ? Ok(0) : SavePrivate(p)))", "FOAM401")]
    [InlineData("Prove(Project).Then(p => Save(p))", null)]
    [InlineData("Load(Project).Then(p => ProveInput(p).Then(_ => SavePrivate(p)))", null)]
    public async Task Generate_Should_ApplyLeafConditions_When_APlanCallsAPrivateStep(string body, string? expected)
    {
        // arrange
        var test = new CompilationTest(
            Prelude
                + $$"""
                [Step] public sealed partial record Run(Project Project)
                {
                    private IStep<int> Execute() => {{body}};
                    private IStep<int> SavePrivate([Requires<CanWrite>] Project project) => Step(() => project.Id);
                    private IStep<bool> Check([Proves<CanWrite>(When = true)] Project project) => Step(() => project.Id > 0);
                    [return: Proves<CanWrite>]
                    private IStep<Project> Prove(Project project) => Step(() => project);
                    private IStep<int> ProveInput([Proves<CanWrite>] Project project) => Step(() => project.Id);
                }
                """);

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(expected is null ? [] : new[] { expected }, issues.Select(static issue => issue.Id));
    }

    [Theory]
    [InlineData("[Requires<WriteScope>]", "", "Read()", "FOAM501")]
    [InlineData("", "", "Read()", "FOAM502")]
    [InlineData("[Requires<WriteScope>]", "", "Write(Read())", null)]
    [InlineData("[Requires<WriteScope>]", "", "Provide(Read(), new WriteScope())", null)]
    [InlineData("[Requires<WriteScope>]", ", Requires<WriteScope>", "Read()", null)]
    [InlineData("", "", "ReadOptional()", null)]
    [InlineData("", "", "Provide(ReadOptional(), new WriteScope())", null)]
    public async Task Generate_Should_ApplyLeafScopes_When_APlanCallsAPrivateStep(
        string requirement,
        string ownerRequirement,
        string body,
        string? expected)
    {
        // arrange
        var entryPoint = expected == "FOAM502" ? " : Mocha.Mediator.IQuery<int>" : "";
        var test = new CompilationTest(
            Prelude
                + $$"""
                [Step{{ownerRequirement}}] public sealed partial record Run{{entryPoint}}
                {
                    private IStep<int> Execute() => {{body}};
                    {{requirement}}
                    private IStep<int> Read() => Step(([Scoped] WriteScope scope) => scope.GetHashCode());
                    private IStep<int> ReadOptional() => Step(([Scoped] WriteScope? scope) => scope?.GetHashCode() ?? 0);
                }
                """,
            withMocha: true);

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(expected is null ? [] : new[] { expected }, issues.Select(static issue => issue.Id));
    }

    [Theory]
    [InlineData("Next.Do(value => SaveValue(value))", "FOAM401")]
    [InlineData("Next.Do(value => Check(value).Then(can => can ? SaveValue(value) : Ok()))", null)]
    [InlineData("Next.Do(value => ProveResult(value).Then(result => SaveValue(result)))", null)]
    [InlineData("Next.Do(value => ProveInput(value).Then(_ => SaveValue(value)))", null)]
    public async Task Generate_Should_KeepTheNamedCondition_When_APrivateStepUsesTheWrapperTypeParameter(
        string body,
        string? expected)
    {
        // arrange
        var test = new CompilationTest(
            Prelude
                + $$"""
                [Step] public sealed partial record Commit<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => {{body}};
                    private IStep<Unit> SaveValue([Requires(nameof(T))] T value) => Step(() => Ok());
                    private IStep<bool> Check([Proves(nameof(T), When = true)] T value) => Step(() => true);
                    [return: Proves(nameof(T))]
                    private IStep<T> ProveResult(T value) => Step(() => value);
                    private IStep<Unit> ProveInput([Proves(nameof(T))] T value) => Step(() => Ok());
                }
                [Step] public sealed partial record Run
                {
                    private IStep<int> Execute() => Commit(Ok(1));
                }
                """);

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(expected is null ? [] : new[] { expected }, issues.Select(static issue => issue.Id));
        Assert.DoesNotContain(
            issues.SelectMany(issue => issue.Properties.Values),
            value => value?.Contains("$T", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task Generate_Should_UseTheWrappersRequirement_When_APrivateStepNeedsTheSameNamedCondition()
    {
        // arrange
        var test = new CompilationTest(
            Prelude
                + """
                [Step] public sealed partial record Commit<T>(IStep<T> Next, [Requires(nameof(T))] T Value)
                {
                    private IStep<T> Execute() => Next.Do(SaveValue(Value));
                    private IStep<Unit> SaveValue([Requires(nameof(T))] T value) => Step(() => Ok());
                }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_RejectTheMissingProof_When_TheProofBelongsToAnotherWrapper(bool referenced)
    {
        // arrange
        const string wrapper = """
            using Foam;
            using static Foam.Flow;
            namespace Library;
            [Step] public sealed partial record Wrap<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => Next.Then(Prove);
                [return: Proves(nameof(T))]
                private IStep<T> Prove(T value) => Step(() => value);
            }
            """;
        const string consumer = """
            using Foam;
            using static Foam.Flow;
            using static Library.Steps;
            using static Shop.Steps;
            namespace Shop;
            [Step] public sealed partial record Save([Requires<int>] int Value)
            {
                private int Execute() => Value;
            }
            [Step] public sealed partial record Run
            {
                private IStep<int> Execute() => Wrap<int>(Ok(1)).Then(value => Save(value));
            }
            """;
        var test = referenced
            ? new CompilationTest(
                consumer,
                reference: new CompilationTest(wrapper, name: "Library").Run().EmitReference())
            : new CompilationTest(consumer);
        if (!referenced)
        {
            test.Add(wrapper, "Wrapper.cs");
        }

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM403", Assert.Single(await run.AnalyzeAsync()).Id);
    }

    [Theory]
    [InlineData("Rejected", null)]
    [InlineData("Rejected<T>", "FOAM505")]
    public async Task Generate_Should_CheckTheErrorContract_When_AWrapperRunsAPrivateStepAfterItsChild(
        string error,
        string? expected)
    {
        // arrange
        var test = new CompilationTest(
            Prelude
                + $$"""
                [Step] public sealed partial record Commit<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => Next.Do(SaveChanges());
                    private IStep<Unit> SaveChanges() => Step<Unit>(() => Error(new {{error}}()));
                }
                [Step] public sealed partial record Run
                {
                    private IStep<int> Execute() => Commit(Ok(1));
                }
                """);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        if (expected is not null)
        {
            Assert.Contains(issues, issue => issue.Id == expected);
        }
        else
        {
            run.AssertValid();
            Assert.Empty(issues);
            var type = run.Output.GetTypeByMetadataName("Shop.Run+Error");
            Assert.NotNull(type);
            Assert.Equal("Rejected", Assert.Single(type.GetUnionCaseFactories()).Parameters[0].Type.Name);
        }
    }

    [Fact]
    public async Task Generate_Should_ReportNoEstablisher_When_OnlyAnotherOperationHasAPrivateProof()
    {
        // arrange
        var test = new CompilationTest(
            Prelude
                + """
                [Step] public sealed partial record Run(Project Project)
                {
                    private IStep<int> Execute() => Load(Project).Then(p => SavePrivate(p));
                    private IStep<int> SavePrivate([Requires<CanWrite>] Project project) => Step(() => project.Id);
                }
                [Step] public sealed partial record Other(Project Project)
                {
                    private IStep<Unit> Execute() => Load(Project).Then(p => Check(p));
                    private IStep<Unit> Check([Proves<CanWrite>] Project project) => Step(() => Ok());
                }
                """);

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM403", Assert.Single(issues).Id);
    }

    [Fact]
    public async Task Generate_Should_CheckTheSecondInput_When_TheNamesDifferInTheirFirstLetters()
    {
        // arrange
        var test = new CompilationTest(
            Prelude
                + """
                [Step] public sealed partial record Run(Project Project)
                {
                    private IStep<int> Execute() => Load(Project).Then(p => Save(Value: p, value: p));
                    private static IStep<int> Save(Project Value, [Requires<CanWrite>] Project value) => Step(() => value.Id);
                }
                """);

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM403", issue.Id);
        Assert.Equal("value", issue.Properties["foam.input"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Generate_Should_ApplyTheProofToTheNamedInput_When_ArgumentsAreReordered(bool first)
    {
        // arrange
        var test = new CompilationTest(
            Prelude
                + $$"""
                [Step] public sealed partial record Run(Project First, Project Second)
                {
                    private IStep<int> Execute()
                        => from p in Load(First)
                           from q in Load(Second)
                           where Guard(value: q, Value: p)
                           from saved in Save(q)
                           select saved;
                    private static IStep<Unit> Guard(
                        {{(first ? "[Proves<CanWrite>] " : "")}}Project Value,
                        {{(first ? "" : "[Proves<CanWrite>] ")}}Project value = null!)
                        => Step(() => {{(first ? "Value" : "value")}}.Id > 0 ? Ok() : Error(new Rejected()));
                }
                """);

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        if (first)
        {
            var issue = Assert.Single(issues);
            Assert.Equal("FOAM401", issue.Id);
            Assert.Contains("using 'Guard'", issue.GetMessage(), StringComparison.Ordinal);
            Assert.Contains("Guard(", issue.GetMessage(), StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(issues);
        }
    }

    [Theory]
    [InlineData("Both<int, string>(Ok(1), \"a\")")]
    [InlineData("Wrap<int>(LoadNumber(1))")]
    [InlineData("Outer(Ok(1))")]
    public async Task Generate_Should_NotRequireTypeArgumentsForTheProof_When_TheNamedFactStaysInItsWrapper(string body)
    {
        // arrange
        var test = new CompilationTest(
            Prelude
                + $$"""
                [Step] public sealed partial record LoadNumber(int Number) { private int Execute() => Number; }
                [Step] public sealed partial record Both<A, B>(IStep<A> Next, B Value)
                {
                    private IStep<A> Execute() => Next.Do(Guard(Value));
                    private IStep<Unit> Guard([Proves(nameof(B))] B value) => Step(() => Ok());
                }
                [Step] public sealed partial record Wrap<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => Next.Then(Guard);
                    [return: Proves(nameof(T))]
                    private IStep<T> Guard(T value) => Step(() => value);
                }
                [Step] public sealed partial record Outer<U>(IStep<U> Next)
                {
                    private IStep<U> Execute() => Wrap(Next);
                }
                [Step] public sealed partial record Run
                {
                    private IStep<int> Execute() => {{body}};
                    public static string ExplainProofs() => Both<int, string>.Plan.Explain() + Wrap<int>.Plan.Explain();
                }
                """,
            withImplementationOutput: true);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.All(
            run.Result.GeneratedSources,
            source =>
            {
                Assert.DoesNotContain("\"$T\"", source.SourceText.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain("\"$B\"", source.SourceText.ToString(), StringComparison.Ordinal);
            });
        using var stream = new MemoryStream();
        Assert.True(run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken).Success);
        stream.Position = 0;
        var context = new AssemblyLoadContext(nameof(PrivateStepConditionTests), isCollectible: true);
        try
        {
            var entry = context.LoadFromStream(stream).GetType("Shop.Run")!.GetMethod("ExplainProofs")!;
            var explained = Assert.IsType<string>(entry.Invoke(null, null));
            Assert.DoesNotContain('$', explained);
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public async Task Generate_Should_UseThePrivateProof_When_AnotherStepInTheWrapperRequiresIt()
    {
        // arrange
        var test = new CompilationTest(
            Prelude
                + """
                [Step] public sealed partial record Need<T>([Requires(nameof(T))] T Value)
                {
                    private Unit Execute() => default;
                }
                [Step] public sealed partial record Wrap<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => Next.Do(value => Check(value).Then(_ => Need(value)));
                    private static IStep<Unit> Check([Proves(nameof(T))] T value) => Step(() => Ok());
                }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_ReportNoVisibleProof_When_AnUnrelatedWrapperHasOnlyARequirement(bool referenced)
    {
        // arrange
        const string wrapper = """
            using Foam;
            namespace Library;
            [Step] public sealed partial record Commit<T>(IStep<T> Next, [Requires(nameof(T))] T Value)
            {
                private IStep<T> Execute() => Next;
            }
            """;
        const string run = """
            [Step] public sealed partial record Run(Project Project)
            {
                private IStep<int> Execute() => from p in Load(Project) from r in Save(p) select r;
            }
            """;
        var test = new CompilationTest(
            Prelude + run,
            reference: referenced ? new CompilationTest(wrapper, name: "Library").Run().EmitReference() : null);
        if (!referenced)
        {
            test.Add(wrapper, "Wrapper.cs");
        }

        // act
        var result = test.Run();
        var issues = await result.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM403", issue.Id);
        Assert.Equal(
            "'Save(p)' requires 'CanWrite' on input 'Project' with value 'p'. No visible step establishes it on 'Project'. "
                + "Add a leaf check with '[Proves<CanWrite>] Project Project' that fails when the check fails. Start with "
                + "'[Step] partial record CheckCanWrite([Proves<CanWrite>] Project Project)'. Compose it before 'Save(p)'. "
                + "Do not declare Proves without implementing the check."
                + DiagnosticMessages.Docs("FOAM403"),
            issue.GetMessage());
        if (!referenced)
        {
            var wrapperSource = Assert
                .Single(
                    result.Result.GeneratedSources,
                    item => item.HintName.EndsWith(".Library.Commit.g.cs", StringComparison.Ordinal))
                .SourceText.ToString();
            Assert.Contains("[global::Foam.RequiresAttribute(\"T\")] T value", wrapperSource, StringComparison.Ordinal);
            Assert.DoesNotContain("ProvesAttribute", wrapperSource, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Generate_Should_ReportTheMissingResultProof_When_AWrapperReturnsItsRequiredValue()
    {
        // arrange
        var test = new CompilationTest(
            Prelude
                + """
                [Step] public sealed partial record IsKnown<T>([Proves(nameof(T))] T Value)
                {
                    private Result<Unit> Execute() => Ok();
                }
                [Step] public sealed partial record SaveKnown([Requires<Project>] Project P)
                {
                    private int Execute() => P.Id;
                }
                [Step] public sealed partial record Swap<T>(IStep<T> Next, [Requires(nameof(T))] T Value)
                {
                    private IStep<T> Execute() => Next.Map(_ => Value);
                }
                [Step] public sealed partial record Run(Project Project)
                {
                    private IStep<int> Execute()
                        => from p in Load(Project)
                           where IsKnown(p)
                           from q in Swap(Load(p), p)
                           from r in SaveKnown(q)
                           select r;
                }
                """);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM401", issue.Id);
        Assert.Equal(
            "'SaveKnown(q)' requires 'Project' on input 'P' with value 'q'. Check 'q' before 'SaveKnown(q)' "
                + "on that path. Do not assign to the checked name in Execute. A written name carries no facts."
                + DiagnosticMessages.Docs("FOAM401"),
            issue.GetMessage());
        var source = run.GetSource("Foam.Composition.Shop.Swap");
        Assert.DoesNotContain("EnsuresTypeParameters", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ProvesAttribute", source, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[return: Ensures<CanWrite>]", "", "Project", "project", "FOAM405")]
    [InlineData("[return: Proves(\"Missing\")]", "", "Project", "project", "FOAM406")]
    [InlineData("", "[Requires(\"Missing\")]", "Project", "project", "FOAM406")]
    [InlineData("[return: Proves<CanWrite>(When = true)]", "", "bool", "true", "FOAM408")]
    [InlineData("", "[Proves<CanWrite>]", "bool", "project.Id > 0", "FOAM409")]
    public async Task Generate_Should_ReportInvalidConditions_When_TheAttributeIsOnAPrivateStep(
        string resultAttribute,
        string inputAttribute,
        string type,
        string value,
        string expected)
    {
        // arrange
        var test = new CompilationTest(
            Prelude
                + $$"""
                [Step] public sealed partial record Run(Project Project)
                {
                    private IStep<{{type}}> Execute() => Read(Project);
                    {{resultAttribute}}
                    private IStep<{{type}}> Read({{inputAttribute}} Project project) => Step(() => {{value}});
                }
                """);

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues, issue => issue.Id == expected);
        Assert.Contains("'Run.Read'", issue.GetMessage(), StringComparison.Ordinal);
    }
}
