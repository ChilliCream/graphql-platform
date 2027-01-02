using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class PrivateResultLeafTests
{
    [Theory]
    [InlineData("Result<int>", "Find(Id)")]
    [InlineData("Result<int>", "(Find(Id))")]
    [InlineData("Result<int>", "(Result<int>)Find(Id)")]
    [InlineData("Result<int>", "Find(Id)!")]
    [InlineData("Result<int>", "Id == 0 ? Ok(0) : Find(Id)")]
    [InlineData("Result<int>", "Id switch { 0 => Ok(0), _ => Find(Id) }")]
    [InlineData("async Task<Result<int>>", "await Task.FromResult(Id) == 0 ? Ok(0) : Find(Id)")]
    [InlineData("Task<Result<int>>", "Task.FromResult(Find(Id))")]
    [InlineData("Result<int>", "Find<int>(Id)")]
    public async Task Analyze_Should_IncludeOnlyTheSelectedHelperError_When_ExecuteReturnsItsResult(
        string signature,
        string outcome)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using System.Threading.Tasks;
            using static Foam.Flow;

            public sealed record Missing;
            public sealed record Ignored;
            [Step] public sealed partial record Read(int Id)
            {
                private {{signature}} Execute() => {{outcome}};
                private Result<int> Find(int id) => Error(new Missing());
                private Result<int> Find<T>(T id) => Error(new Missing());
                private Result<int> Find(long id) => Error(new Ignored());
                private Result<int> Unused() => Error(new Ignored());
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(diagnostics);
        Assert.Equal(["Missing"], ReadErrors(run));
    }

    [Fact]
    public async Task Analyze_Should_IncludeBothErrors_When_HelpersReturnFromALoopAndThroughRecursion()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;

            public sealed record Empty;
            public sealed record Negative;
            [Step] public readonly partial record struct Read(int Id)
            {
                private Result<int> Execute() => Find(Id);

                private static Result<int> Find(int id)
                {
                    for (var remaining = id; remaining > 0; remaining--)
                    {
                        if (remaining == 1)
                        {
                            return Find(remaining - 1);
                        }
                    }

                    if (id < 0)
                    {
                        return Error(new Negative());
                    }

                    return NoValue();
                }

                private static Result<int> NoValue() => Error(new Empty());
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(diagnostics);
        Assert.Equal(["Empty", "Negative"], ReadErrors(run));
    }

    [Theory]
    [InlineData("Find(Id)", "default")]
    [InlineData("(Find(Id))", "default")]
    [InlineData("(Result<int>)Find(Id)", "default")]
    [InlineData("Find(Id)!", "default")]
    [InlineData("Id > 0 ? Ok(1) : Find(Id)", "default")]
    [InlineData("Id switch { 1 => Ok(1), _ => Find(Id) }", "default")]
    [InlineData("Find<int>(Id)", "default")]
    public async Task Analyze_Should_ReportTheHelperReturn_When_ItsOutcomeCannotBeRead(string outcome, string failure)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            public sealed record Missing;
            [Step] public sealed partial record Read(int Id)
            {
                private Result<int> Execute() => {{outcome}};
            }
            """);
        test.Add(
            $$"""
            using Foam;
            using static Foam.Flow;

            public sealed partial record Read
            {
                private static Result<int> Find<T>(T id)
                {
                    return {{failure}};
                }
            }
            """,
            "Find.cs");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM301", diagnostic.Id);
        Assert.Equal(("Find.cs", failure), (diagnostic.Location.SourceTree!.FilePath, ReadSite(diagnostic)));
        Assert.Equal(
            $"'Read.Find' returns an unclear outcome. Found '{failure}' on the 'return' path. "
                + "Return an explicit Foam outcome: use 'Ok(value)' for success or 'Error(error)' for failure, "
                + "with the actual payload. Do not return a default result. "
                + "See https://chillicream.com/docs/foam/diagnostics/foam301 or "
                + "docs/diagnostics/foam301.md in the Foam package.",
            diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("", "base.Find(Id)")]
    [InlineData("Result<int> Find(int id) => Error(new Ignored());", "Find(Id)")]
    [InlineData("var result = Find(Id);", "result")]
    [InlineData("", "await FindAsync(Id)")]
    public async Task Analyze_Should_RejectTheUnreadableArm_When_OnlyTheOtherArmCallsAPrivateResultMethod(
        string statement,
        string rejected)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using System.Threading.Tasks;
            using static Foam.Flow;

            public sealed record Missing;
            public sealed record Ignored;
            public abstract record Base
            {
                protected Result<int> Find(int id) => Error(new Ignored());
            }

            [Step] public sealed partial record Read(int Id) : Base
            {
                private async Task<Result<int>> Execute()
                {
                    var id = await Task.FromResult(Id);
                    {{statement}}
                    return id > 0 ? this.Find(id) : {{rejected}};
                }

                private Result<int> Find(long id) => Error(new Missing());
                private static Task<Result<int>> FindAsync(int id)
                    => Task.FromResult<Result<int>>(Error(new Ignored()));
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(("FOAM301", rejected), (diagnostic.Id, ReadSite(diagnostic)));
        Assert.Equal(["Missing"], ReadErrors(run));
    }

    [Theory]
    [InlineData("internal sealed record Missing;", "Find()", "Find() => Error(new Missing());", "FOAM222")]
    [InlineData("public sealed record Missing<T>;", "Find<int>()", "Find<T>() => Error(new Missing<T>());", "FOAM505")]
    public async Task Generate_Should_RejectTheError_When_TheHelperCannotExposeItsType(
        string error,
        string call,
        string helper,
        string expected)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            {{error}}
            [Step] public sealed partial record Read
            {
                private Result<int> Execute() => {{call}};
                private static Result<int> {{helper}}
            }
            """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(expected, Assert.Single(diagnostics).Id);
    }

    [Fact]
    public async Task Analyze_Should_RejectTheMissingError_When_GenerationChangesTheSelectedOverload()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;

            public sealed record Missing;
            [Step] public sealed partial record Seed { private int Execute() => 1; }
            [Step] public sealed partial record Read
            {
                private Result<int> Execute() => Find(new Seed());
                private static Result<int> Find(object value) => Ok(1);
                private static Result<int> Find(IStep<int, Never> value) => Error(new Missing());
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(("FOAM301", "Find(new Seed())"), (diagnostic.Id, ReadSite(diagnostic)));
        Assert.Equal([], ReadErrors(run));
        Assert.Equal(
            "The call 'Find(new Seed())' in 'Read.Execute' can return an error not in the generated contract. "
                + "Give the argument an explicit type or give the intended method its own name. "
                + "See https://chillicream.com/docs/foam/diagnostics/foam301 or "
                + "docs/diagnostics/foam301.md in the Foam package.",
            diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("Error((dynamic)new Missing())", "dynamic")]
    [InlineData("Error((object)new Missing())", "object")]
    [InlineData("Error(new { Id = 1 })", "<anonymous type: int Id>")]
    public async Task Analyze_Should_ReportTheSameErrorTypeDiagnostic_When_ANonConcreteErrorIsForwarded(
        string failure,
        string type)
    {
        // arrange
        var direct = Create($"private Result<int> Execute() => {failure};");
        var forwarded = Create($"private Result<int> Execute() => Fail(); private Result<int> Fail() => {failure};");

        // act
        var directDiagnostics = await direct.Run().AnalyzeAsync();
        var forwardedDiagnostics = await forwarded.Run().AnalyzeAsync();

        // assert
        var diagnostic = Assert.Single(forwardedDiagnostics);
        Assert.Equal(("FOAM302", failure), (diagnostic.Id, ReadSite(diagnostic)));
        Assert.Equal(
            $"'{failure}' in 'global::Read' has no verified error type. "
                + $"The error type is '{type}' and the contract expects 'none'. "
                + $"Use a concrete error type in '{failure}'. Do not use 'object' as the error type. "
                + "See https://chillicream.com/docs/foam/diagnostics/foam302 or "
                + "docs/diagnostics/foam302.md in the Foam package.",
            diagnostic.GetMessage());
        Assert.Equal(Assert.Single(directDiagnostics).GetMessage(), diagnostic.GetMessage());

        static CompilationTest Create(string methods)
        {
            var test = new CompilationTest(
                $$"""
                using Foam;
                using static Foam.Flow;
                public sealed record Missing;
                [Step] public sealed partial record Read { {{methods}} }
                """);
            test.AddReference(
                MetadataReference.CreateFromFile(typeof(Microsoft.CSharp.RuntimeBinder.Binder).Assembly.Location));
            return test;
        }
    }

    [Fact]
    public async Task Analyze_Should_IncludeTheError_When_AHelperHasOneCandidateBeforeGeneration()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;

            public sealed record Missing;
            public sealed record MissingSeed;
            [Step] public sealed partial record Seed { private Result<int> Execute() => Error(new MissingSeed()); }
            [Step] public sealed partial record Read
            {
                private Result<int> Execute()
                {
                    Seed.Error? error = null;
                    return Find(error);
                }

                private static Result<int> Find(object? error) => Error(new Missing());
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(diagnostics);
        Assert.Equal(["Missing"], ReadErrors(run));
    }

    [Theory]
    [InlineData("new Seed()")]
    [InlineData("Id == 0 ? new Seed() : Ok(1)")]
    public async Task Analyze_Should_ReportOnlyTheUnclearOutcome_When_AHelperReturnsAStep(string outcome)
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;

            [Step] public sealed partial record Seed { private int Execute() => 1; }
            [Step] public sealed partial record Read(int Id) { private Result<int> Execute() => Find(); }
            """);
        test.Add(
            $$"""
            using Foam;
            using static Foam.Flow;

            public sealed partial record Read { private Result<int> Find() => {{outcome}}; }
            """,
            "Find.cs");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(
            ("FOAM301", "Find.cs", "new Seed()"),
            (diagnostic.Id, diagnostic.Location.SourceTree!.FilePath, ReadSite(diagnostic)));
    }

    [Theory]
    [InlineData("notnull", "Error(error)")]
    [InlineData("new()", "Error(new T())")]
    public async Task Generate_Should_NameTheHelper_When_ItsErrorTypeIsOpen(string constraint, string error)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            public sealed record Missing;
            public sealed record T;
            [Step] public sealed partial record Read
            {
                private Result<int> Execute() => Fail(new Missing());
                private static Result<int> Fail<T>(T error) where T : {{constraint}} => {{error}};
            }
            """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        var diagnostic = Assert.Single(diagnostics);
        var site = test
            .Compilation.SyntaxTrees.Single()
            .GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan);
        Assert.Equal(("FOAM505", error), (diagnostic.Id, site));
        Assert.Equal(
            "The private result method 'Read.Fail' has an error type 'T' that depends on a type parameter. "
                + "Use a concrete error type in this method. "
                + "See https://chillicream.com/docs/foam/diagnostics/foam505 or "
                + "docs/diagnostics/foam505.md in the Foam package.",
            diagnostic.GetMessage());
    }

    [Fact]
    public async Task Analyze_Should_ReportTheCall_When_TheDeclaredReturnTypeIsATypeParameter()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            [Step] public sealed partial record Read
            {
                private Result<int> Execute() => Same(Ok(1));
                private static T Same<T>(T result) => result;
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(("FOAM301", "Same(Ok(1))"), (diagnostic.Id, ReadSite(diagnostic)));
    }

    [Fact]
    public async Task Analyze_Should_AcceptExplicitSuccess_When_ExecuteUsesResultPreservingSyntax()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            [Step] public sealed partial record Read(int Id)
            {
                private Result<int> Execute() => Id == 0 ? Ok(1)! : (Result<int>)Ok(Id);
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(diagnostics);
        Assert.Empty(ReadErrors(run));
    }

    [Fact]
    public async Task Generate_Should_RefreshOnlyTheChangedContract_When_AHelperIsInAnotherFile()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;

            [Step] public sealed partial record Read
            {
                private Result<int> Execute() => Find();
            }
            """,
            withImplementationOutput: true);
        const string helper = """
            using Foam;
            using static Foam.Flow;

            public sealed record Missing;
            public sealed record Archived;
            public sealed partial record Read
            {
                private static Result<int> Find() => Error(new Missing());
            }
            """;
        test.Add(helper, "Find.cs");
        test.Add("public sealed record Unrelated(int Id);", "Unrelated.cs");
        var before = test.Run();

        // act
        test.Replace("Find.cs", helper.Replace("new Missing()", "new Archived()", StringComparison.Ordinal));
        var changed = test.Run();
        test.Replace("Unrelated.cs", "public sealed record Unrelated(string Name);");
        var unrelated = test.Run();

        // assert
        changed.AssertValid();
        Assert.Empty(await unrelated.AnalyzeAsync());
        Assert.Equal(["Missing"], ReadErrors(before));
        Assert.Equal(["Archived"], ReadErrors(changed));
        Assert.Equal(1, unrelated.Count("Foam.Steps.Files", IncrementalStepRunReason.Cached));
        Assert.Equal(["Archived"], ReadErrors(unrelated));
    }

    [Theory]
    [InlineData("Ok(step)", "")]
    [InlineData("Save(step)", "private static Result<T> Save<T, TKind>(IRunnable<T, TKind> input) => Ok(input);")]
    public async Task Analyze_Should_ReportTheArgument_When_ALeafOutcomeWouldRunAStep(string outcome, string helper)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            [Step] public sealed partial record Load { private int Execute() => 1; }
            [Step] public sealed partial record Read
            {
                private Result<int> Execute()
                {
                    IRunnable<int, Never> step = new Load();
                    return {{outcome}};
                }
                {{helper}}
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(("FOAM205", helper.Length == 0 ? "step" : "input"), (diagnostic.Id, ReadSite(diagnostic)));
    }

    [Theory]
    [InlineData(9, true, false, false)]
    [InlineData(140, false, false, false)]
    [InlineData(9, true, true, false)]
    [InlineData(9, true, true, true)]
    [InlineData(140, false, true, true)]
    public async Task Analyze_Should_MatchInlineErrors_When_ResultHelpersShareTheirCalls(
        int count,
        bool recursive,
        bool composition,
        bool generic)
    {
        // arrange
        var helpers = new System.Text.StringBuilder();
        if (generic)
        {
            helpers.AppendLine("private static Result<int> Fail<T>() where T : notnull, new() => Error(new T());");
        }
        for (var i = 0; i < count; i++)
        {
            var outcome = generic ? "Fail<Missing>()" : "Error(new Missing())";
            if (recursive)
            {
                foreach (var next in Enumerable.Range(0, count).Where(next => next != i))
                {
                    outcome = $"n == {next} ? Find{next}(n - 1) : {outcome}";
                }
            }
            else if (i + 1 < count)
            {
                outcome = $"Find{i + 1}(n - 1)";
            }
            helpers.AppendLine($"private Result<int> Find{i}(int n) => {outcome};");
        }
        var twin = Create(composition ? "Id == 0 ? Ok(0) : Error(new Missing())" : "Error(new Missing())", "");
        var local = Create("Find0(Id)", helpers.ToString());

        // act
        var expected = twin.Run();
        var actual = local.Run();

        // assert
        expected.AssertValid();
        Assert.Empty(await expected.AnalyzeAsync());
        Assert.Empty(await actual.AnalyzeAsync());
        actual.AssertValid();
        Assert.Equal(["Missing"], ReadErrors(expected));
        Assert.Equal(ReadErrors(expected), ReadErrors(actual));

        CompilationTest Create(string body, string methods)
            => new(
                $$"""
                using Foam;
                using static Foam.Flow;
                public sealed record Missing;
                [Step] public sealed partial record Read(int Id)
                {
                    private {{(composition ? "IStep<int>" : "Result<int>")}} Execute() => {{body}};
                    {{methods}}
                }
                """);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    public async Task Analyze_Should_ReadErrorsWithoutHittingTheLimit_When_GenericHelpersCallTheSameHub(int count)
    {
        // arrange
        var branches = string.Join(", ", Enumerable.Range(0, count).Select(i => $"{i} => Find{i}<Missing>(n)"));
        var helpers = string.Join(
            '\n',
            Enumerable
                .Range(0, count)
                .Select(i =>
                    $"private static Result<int> Find{i}<T>(int n) where T : notnull, new() => n > 0 ? Hub(n - 1) : Error(new T());"
                ));
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            public sealed record Missing;
            [Step] public sealed partial record Read(int Id)
            {
                private IStep<int> Execute() => Hub(Id);
                private static Result<int> Hub(int n) => n switch { {{branches}}, _ => Ok(n) };
                {{helpers}}
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        run.AssertValid();
        Assert.Equal(["Missing"], ReadErrors(run));
    }

    [Fact]
    public async Task Analyze_Should_KeepTheTraversalLimit_When_AChainHasTooManyGenericCalls()
    {
        // arrange
        var helpers = new System.Text.StringBuilder();
        for (var i = 0; i < 140; i++)
        {
            var outcome = i == 139 ? "Ok(1)" : $"Find{i + 1}<T>()";
            helpers.AppendLine($"private static Result<int> Find{i}<T>() => {outcome};");
        }
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            [Step] public sealed partial record Read
            {
                private IStep<int> Execute() => Find0<int>();
                {{helpers}}
            }
            """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(("FOAM231", "Find128<T>()"), (diagnostic.Id, ReadSite(diagnostic)));
    }

    [Fact]
    public async Task Analyze_Should_RejectChangedRecursion_When_ItGoesThroughANonGenericMethod()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            [Step] public sealed partial record Read(int Id)
            {
                private IStep<int> Execute() => Find<string>(Id);
                private static Result<int> Find<T>(int n) => n > 0 ? Next(n - 1) : Ok(n);
                private static Result<int> Next(int n) => Find<int>(n);
            }
            """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(("FOAM231", "Find<int>(n)"), (diagnostic.Id, ReadSite(diagnostic)));
    }

    private static string ReadSite(Diagnostic diagnostic)
        => diagnostic
            .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan);

    private static string[] ReadErrors(RunResult run)
        => run.Output.GetTypeByMetadataName("Read+Error")
            ?.GetUnionCaseFactories()
            .SelectMany(static factory => factory.Parameters)
            .Select(static parameter => parameter.Type.ToDisplayString())
            .ToArray()
        ?? [];
}
