using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class PlanTests
{
    private const string Header =
        """
        using Foam;
        using static Foam.Flow;
        using static Orders.SExtensions;

        namespace Orders;

        public record Item(int Id);
        public record Missing(int Id);
        public record Denied;
        public record Conflict;
        public record Writable;

        public static partial class S
        {
            [Step]
            public readonly partial record struct Load(int Id)
            {
                private Result<Item> Execute() => Id > 0 ? Ok(new Item(Id)) : Error(new Missing(Id));
            }

            [Step]
            public sealed partial record Authorize([Ensures<Writable>] Item Item)
            {
                private static bool IsWritable([Proves<Writable>] Item item) => item.Id > 5;

                private IStep<Unit> Execute() => IsWritable(Item) ? Ok() : Error(new Denied());
            }

            [Step]
            public readonly partial record struct Save([Requires<Writable>] Item Item)
            {
                private Result<Item> Execute() => Ok(Item);
            }
        }

        """;

    [Fact]
    public async Task Generate_Should_EmitCheckedCommands_When_TheSamePlanUsesQueriesAndMethods()
    {
        // arrange
        var test = new CompilationTest(Header + """
            [Step]
            public sealed partial record WriteWithQuerySyntax(int Id)
            {
                private IStep<Item> Execute()
                    => from item in Load(Id)
                       where Authorize(item)
                       from saved in Save(item)
                       select saved;
            }

            [Step]
            public sealed partial record WriteWithMethods(int Id)
            {
                private IStep<Item> Execute() => Load(Id).Do(x => Authorize(x)).Then(x => Save(x));
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Fluent", "GetProjectById(Id).OrElse(failure => failure switch { ProjectNotFound e => CreateProject(e.Id), _ => failure })")]
    [InlineData("Query", "from p in GetProjectById(Id).OrElse(failure => failure switch { ProjectNotFound e => CreateProject(e.Id), _ => failure }) select p")]
    public async Task Generate_Should_KeepOtherFailures_When_OnlyMissingProjectsAreCreated(
        string caseName,
        string expression)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using static Foam.Flow;
            using static SExtensions;

            public record Project(int Id);
            public record ProjectNotFound(int Id);
            public record AccessDenied;
            public record NameConflict;

            public static partial class S
            {
                [Step]
                public readonly partial record struct GetProjectById(int Id)
                {
                    private Result<Project> Execute() => Id switch
                    {
                        < 0 => Error(new AccessDenied()),
                        0 or 1 => Error(new ProjectNotFound(Id)),
                        _ => Ok(new Project(Id))
                    };
                }

                [Step]
                public readonly partial record struct CreateProject(int Id)
                {
                    private Result<Project> Execute() => Id == 0 ? Ok(new Project(Id)) : Error(new NameConflict());
                }
            }

            [Step]
            public sealed partial record GetOrCreate(int Id)
            {
                private IStep<Project> Execute()
                    => {{expression}};
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var error = run.Output.GetTypeByMetadataName("GetOrCreate+Error")!;
        Assert.Equal(["AccessDenied", "NameConflict"],
            error.GetUnionCaseFactories().SelectMany(c => c.Parameters).Select(p => p.Type.Name).Order());
        await run.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("QueryWhere", "from item in Load(Id) where Authorize(item) from saved in Save(item) select saved")]
    [InlineData("FluentChecks", "Load(Id).Do(x => Authorize(x)).Then(x => Save(x))")]
    [InlineData("FluentAndOperator", "Load(Id).Do(Steps.Authorize).Then(x => Save(x))", true)]
    [InlineData("FluentAndOperatorGrouped", "Load(Id).Do(item => S.Authorize(item)).Then(x => Save(x))")]
    [InlineData("QueryAlias", "from item in Load(Id) let copy = item where Authorize(copy) from saved in Save(item) select saved")]
    [InlineData("NestedThen", "Load(Id).Then(x => Authorize(x).Then(_ => Save(x)))")]
    public async Task Generate_Should_PreserveFacts_When_StylesAreMixed(
        string caseName,
        string expression,
        bool legacy = false)
    {
        // arrange
        var test = Composition(expression, legacy);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(["Denied", "Missing"], ErrorCases(run));
        await run.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("from x in Load(Id) let copy = x where Authorize(copy) from y in Save(x) select y")]
    [InlineData("from x in Load(Id) where Authorize(x) let copy = x from y in Save(copy) select y")]
    [InlineData("from x in Load(Id) where Authorize(x) let first = x let copy = first from y in Save(copy) select y")]
    [InlineData("from x in Load(Id) where Authorize(x) let copy = x! from y in Save(copy) select y")]
    [InlineData("from x in Load(Id) where Authorize(x) let copy = (Item)x from y in Save(copy) select y")]
    [InlineData("from x in Load(Id) where Authorize(x) let copy = (object)x from y in SaveObject(copy) select y")]
    [InlineData("Load(Id).Then(x => x switch { var copy => Authorize(copy).Then(_ => Save(x)) })")]
    [InlineData("Load(Id).Do(x => Authorize(x)).Then(x => x switch { var copy => Save(copy) })")]
    [InlineData("Load(Id).Do(x => Authorize(x)).Then(x => x switch { Item copy => Save(copy) })")]
    [InlineData("Load(Id).Then(x => Ok((object)x).Do(_ => Authorize(x)).Then(copy => SaveObject(copy)))")]
    [InlineData("Load(Id).Do(x => Authorize(x)).Map(x => (object)x).Then(copy => SaveObject(copy))")]
    [InlineData("Load(Id).Do(x => Authorize(x)).Map(x => (object)x).Map(o => (Item)o).Then(copy => Save(copy))")]
    public async Task Generate_Should_KeepFacts_When_ACheckedValueIsCopied(string expression)
    {
        // The imports decide how C# types a copy before the factories exist.
        foreach (var imports in new[] { "", "using System.Linq;\n" })
        {
            // arrange
            var test = CopyingComposition(imports, expression);

            // act
            var run = test.Run();

            // assert
            run.AssertValid();
            Assert.Empty(await run.AnalyzeAsync());
        }
    }

    [Theory]
    [InlineData("from x in Load(Id) let copy = x from y in Save(copy) select y", "FOAM401")]
    [InlineData(
        "from x in Load(Id) from other in Load(Id) where Authorize(x) let copy = other from y in Save(copy) select y",
        "FOAM401")]
    [InlineData(
        "from x in Load(Id) where Authorize(x) let copy = (Money)x from y in SaveObject(copy) select y",
        "FOAM403")]
    [InlineData(
        "Load(Id).Do(x => Authorize(x)).Then(x => (Money)x switch { var copy => SaveObject(copy) })",
        "FOAM403")]
    [InlineData(
        "LoadPoint(Id).Do(p => AuthorizePoint(p)).Then(p => p switch { object copy => SaveObject(copy) })",
        "FOAM403")]
    public void Generate_Should_RejectWrite_When_TheCopyIsNotTheCheckedValue(string expression, string id)
    {
        foreach (var imports in new[] { "", "using System.Linq;\n" })
        {
            // arrange
            var test = CopyingComposition(imports, expression);

            // act
            var run = test.Run();

            // assert
            Assert.Equal(id, Assert.Single(run.GeneratorDiagnostics).Id);
        }
    }

    [Theory]
    [InlineData("MissingCheck", "Load(Id).Then(x => Save(x))")]
    [InlineData("ReconstructedValue", "Load(Id).Do(x => Authorize(x)).Then(x => Save(new Item(x.Id)))")]
    [InlineData("RecoveredCheck", "from x in Load(Id) where Authorize(x).OrElse(failure => failure switch { Denied => Ok(), _ => failure }) from y in Save(x) select y")]
    [InlineData("ReplacedValue", "Load(Id).Do(x => Authorize(x)).OrElse(failure => failure switch { Denied => Ok(new Item(1)), _ => failure }).Then(y => Save(y))")]
    [InlineData("DifferentInstances", "from a in Load(Id) from b in Load(Id) where Authorize(a) from y in Save(b) select y")]
    [InlineData("ConditionalCheck", "Load(Id).Do(p => When(Id == 0, Authorize(p))).Then(x => Save(x))")]
    public async Task Generate_Should_RejectWrite_When_AnySuccessfulPathLacksProof(
        string caseName,
        string expression)
    {
        // arrange
        var test = Composition(expression);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM401", issue.Id);
        Assert.Equal("Steps.cs", issue.Location.GetLineSpan().Path);
        Assert.True(issue.Location.SourceSpan.Length > 0);
        await run.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(
        "RetryMissing",
        "Load(Id).OrElse(failure => failure switch { Missing e => Load(e.Id), _ => failure })",
        "Missing")]
    [InlineData(
        "ProvidedToken",
        "Provide(Load(Id), System.Threading.CancellationToken.None, () => Error(new Denied()))",
        "Denied,Missing")]
    [InlineData(
        "MapError",
        "Load(Id).MapError(failure => failure switch { Missing => new Denied(), _ => failure })",
        "Denied")]
    [InlineData(
        "RecoverToValue",
        "Load(Id).OrElse(failure => failure switch { Missing e => Ok(new Item(e.Id)), _ => failure })",
        "")]
    [InlineData(
        "TranslateFailure",
        "Load(Id).OrElse(failure => failure switch { Missing => (Result<Item>)Error(new Conflict()), _ => failure })",
        "Conflict")]
    [InlineData("ConditionalFailure", "Load(Id).Then(x => x.Id == 1 ? Ok(x) : Error(new Denied()))", "Denied,Missing")]
    [InlineData("FluentSequence", "Load(Id).Then(Load(2))", "Missing")]
    [InlineData("Switch", "Load(Id).Then(IStep<Item> (x) => x.Id switch { 1 => Load(2), _ => Ok(x) })", "Missing")]
    public async Task Generate_Should_CollectOnlyEscapingErrors_When_Composing(
        string caseName,
        string expression,
        string cases)
    {
        // arrange
        var test = Composition(expression);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(cases.Split(',', StringSplitOptions.RemoveEmptyEntries), ErrorCases(run));
        await run.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_RequirePermission_When_RecoveryReplacesCheckedItem()
    {
        // arrange
        const string source = Header
            + """
                [Step]
                public readonly partial record struct Checked(int Id)
                {
                    private IStep<Item> Execute() => Load(Id).Do(p => Authorize(p));
                }

                [Step]
                public sealed partial record Write(int Id)
                {
                    private IStep<Item> Execute()
                        => new Checked(Id).OrElse(failure => failure switch { Missing e => Load(e.Id), _ => failure }).Then(x => Save(x));
                }
                """;

        // act
        var run = new CompilationTest(source).Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM401", issue.Id);
        Assert.Equal(DiagnosticMessages.MissingCondition("Save(x)", "Writable", "Item", "x"), DiagnosticMessages.ConditionSubject(issue));
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_PropagateChecks_When_RecoveryCanOnlyFail()
    {
        // arrange
        var test = Composition(
            "from x in Load(Id) where Authorize(x).OrElse(failure => failure switch { Denied => (Result<Unit>)Error(new Conflict()), _ => failure }) from y in Save(x) select y");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(["Conflict", "Missing"], ErrorCases(run));
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("ImpossibleRecovery", "Load(Id).OrElse(failure => failure switch { Conflict => Load(1), _ => failure })", "CS8121")]
    [InlineData("FallibleCleanup", "Load(Id).Then(x => Ok(x).Finally(Authorize(x)))", "FOAM503")]
    [InlineData("ReconstructedCheck", "Load(Id).Do(x => Authorize(new Item(x.Id)))", "FOAM404")]
    [InlineData("CatchAll", "Load(Id).OrElse(Load(2))", "FOAM304")]
    [InlineData("UnknownCall", "Hidden(Id)", "FOAM210")]
    public async Task Generate_Should_DiagnoseInvalidOrSuspiciousWork_When_ContractIsKnown(
        string caseName,
        string body,
        string id)
    {
        // arrange
        var test = Composition(body);

        // act
        var run = test.Run();

        // assert
        var diagnostic = id == "CS8121"
            ? Assert.Single(run.Output.GetDiagnostics(TestContext.Current.CancellationToken), issue => issue.Id == id)
            : Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(id, diagnostic.Id);
        Assert.Equal(id == "FOAM304" ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error, diagnostic.Severity);
        var snapshot = id == "CS8121" ? run.GetSnapshot(caseName, diagnostics: [diagnostic]) : run.GetSnapshot(caseName);
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_PropagateErrors_When_CallingAComposition()
    {
        // arrange
        const string source = Header
            + """
                [Step]
                public readonly partial record struct Update(int Id)
                {
                    private IStep<Item> Execute() => Load(Id).Do(x => Authorize(x)).Then(x => Save(x));
                }

                [Step]
                public sealed partial record Read(int Id)
                {
                    private IStep<Item> Execute() => new Update(Id);
                }
                """;

        // act
        var run = new CompilationTest(source).Run();

        // assert
        run.AssertValid();
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    private static CompilationTest Composition(string expression, bool legacy = false)
        => new(
            (
                legacy
                    ? LegacyFactoryFixture
                        .Ungroup(Header)
                        .Replace("Orders.SExtensions", "Orders.Steps", StringComparison.Ordinal)
                    : Header)
                + $$"""
                [Step]
                public sealed partial record Write(int Id)
                {
                    private IStep<Item> Execute() => {{expression}};
                }
                """);

    private static CompilationTest CopyingComposition(string imports, string expression)
        => new(imports + Header
        + $$"""
                public record Money(int Id)
                {
                    public static explicit operator Money(Item item) => new(item.Id);
                }

                public readonly record struct Point(int Id);

                public static partial class S
                {
                    [Step]
                    public readonly partial record struct LoadPoint(int Id)
                    {
                        private Result<Point> Execute() => Ok(new Point(Id));
                    }

                    [Step]
                    public sealed partial record AuthorizePoint([Ensures<Writable>] Point Point)
                    {
                        private static bool IsWritable([Proves<Writable>] Point point) => true;

                        private IStep<Unit> Execute() => IsWritable(Point) ? Ok() : Error("unchecked");
                    }

                    [Step]
                    public readonly partial record struct SaveObject([Requires<Writable>] object Value)
                    {
                        private Result<Item> Execute() => Ok(new Item(0));
                    }
                }

                [Step]
                public sealed partial record Write(int Id)
                {
                    private IStep<Item> Execute() => {{expression}};
                }
                """);

    private static string[] ErrorCases(RunResult run)
        => run.Output.GetTypeByMetadataName("Orders.Write+Error")
            ?.GetUnionCaseFactories()
            .Where(c => c.Parameters.Length == 1)
            .Select(c => c.Parameters[0].Type.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray() ?? [];
}
