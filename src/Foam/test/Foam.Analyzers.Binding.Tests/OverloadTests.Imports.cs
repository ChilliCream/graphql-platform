using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Tests;

public sealed partial class OverloadTests
{
    private const string OnlyProjects = "global using static Projects.SExtensions;";

    private const string OnlyProjectsWithInitiativesInScope = OnlyProjects + "\nglobal using Initiatives;";

    private const string MissingImport = "No step named 'CanWrite'. Write 'global::Initiatives.S.CanWrite(...)'.";

    private const string HiddenImport =
        "'CanWrite' is also declared in 'Projects', but a nearer 'using static' hides it. "
        + "Put both imports in the same place or write 'global::Projects.S.CanWrite(...)'.";

    private const string InitiativeThenProject = """
        from i in Ok(new Initiative(2, "ann"))
        from p in Projects.S.GetProjectById(1)
        where CanWrite(Session, i)
        where CanWrite(Session, p)
        from r in Projects.S.RenameProject(p)
        select r
        """;

    [Theory]
    [InlineData(InitiativeThenProject)]
    [InlineData(
        "Ok(new Initiative(2, \"ann\")).Then(i => CanWrite(Session, i)).Then(_ => Projects.S.GetProjectById(1)).Map(p => p.Id)")]
    public async Task Analyze_Should_NameTheMissingImport_When_OnlyAStepOfAnotherNamespaceFits(string body)
    {
        // arrange
        var test = CreateWrite(body, OnlyProjectsWithInitiativesInScope);

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        Assert.Equal(("FOAM210", MissingImport + DiagnosticMessages.Docs("FOAM210")), (issue.Id, issue.GetMessage()));
        Assert.Equal("CanWrite", ReadSite(issue));
        Assert.Equal("global::Initiatives.S.CanWrite", issue.Properties["foam.fix"]);
        Assert.Equal("global::Initiatives.S.CanWrite(Session, Initiative)", issue.Properties["foam.candidates"]);
        Assert.Equal(["CS1503"], ReadErrors(run));
    }

    [Theory]
    [InlineData("global using static Initiatives.SExtensions;", "CanWrite(Session, i)")]
    [InlineData("", "global::Initiatives.S.CanWrite(Session, i)")]
    public async Task Link_Should_BuildTheAdvice_When_AnImportWasMissing(string import, string call)
    {
        // arrange
        var test = CreateWrite(
            InitiativeThenProject.Replace("CanWrite(Session, i)", call, StringComparison.Ordinal),
            OnlyProjectsWithInitiativesInScope + "\n" + import);

        // act
        var observation = await OverloadObservation.ReadAsync(test, "App.Case", Ann);

        // assert
        AssertChosen(
            "Projects.S.GetProjectById, Initiatives.S.CanWrite, Projects.S.CanWrite, Projects.S.RenameProject",
            "Initiatives.S.CanWrite, Projects.S.CanWrite",
            observation);
    }

    [Fact]
    public async Task Analyze_Should_NameTheMissingImportAtEachCall_When_AnEarlierClauseFailsToo()
    {
        // arrange
        var test = CreateWrite(
            InitiativeThenProject.Replace(
                "where CanWrite(Session, p)",
                "where CanWrite(Session, i)",
                StringComparison.Ordinal),
            OnlyProjectsWithInitiativesInScope);

        // act
        var issues = await test.Run(allowAuthoredErrors: true).AnalyzeAsync();

        // assert
        Assert.Equal(["FOAM210", "FOAM210", "FOAM401"], issues.Select(static issue => issue.Id));
    }

    [Fact]
    public async Task Analyze_Should_NameTheMissingImport_When_TheOtherStepIsReferenced()
    {
        // arrange
        var library = CreateLibrary(InitiativeSteps);
        var test = new CompilationTest(DeclareCase(InitiativeThenProject), reference: library.EmitReference());
        test.Add(ProjectSteps, "Projects.cs");
        test.Add(OnlyProjectsWithInitiativesInScope, "Imports.cs");

        // act
        var issue = Assert.Single(await test.Run(allowAuthoredErrors: true).AnalyzeAsync());

        // assert
        Assert.Equal(("FOAM210", MissingImport + DiagnosticMessages.Docs("FOAM210")), (issue.Id, issue.GetMessage()));
    }

    [Fact]
    public async Task Analyze_Should_NameTheHiddenImport_When_ANearerImportHidesTheStepThatFits()
    {
        // arrange
        var test = CreateWrite(Rename, OnlyProjects, namespaceImports: "using static Initiatives.SExtensions;");

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issues = await run.AnalyzeAsync();

        // assert
        // The failed check establishes nothing for the rename.
        Assert.Equal(["FOAM210", "FOAM401"], issues.Select(static issue => issue.Id));
        Assert.Equal(HiddenImport + DiagnosticMessages.Docs("FOAM210"), issues[0].GetMessage());
        Assert.Equal("CanWrite", ReadSite(issues[0]));
        Assert.Equal("global::Projects.S.CanWrite", issues[0].Properties["foam.fix"]);
        Assert.Equal(["CS1503"], ReadErrors(run));
    }

    [Theory]
    [InlineData("using static Projects.SExtensions;\nusing static Initiatives.SExtensions;", "CanWrite(Session, p)")]
    [InlineData("using static Initiatives.SExtensions;", "global::Projects.S.CanWrite(Session, p)")]
    public async Task Link_Should_BuildTheAdvice_When_AnImportWasHidden(string namespaceImports, string call)
    {
        // arrange
        var test = CreateWrite(
            Rename.Replace("CanWrite(Session, p)", call, StringComparison.Ordinal),
            OnlyProjects,
            namespaceImports: namespaceImports);

        // act
        var observation = await OverloadObservation.ReadAsync(test, "App.Case", Ann);

        // assert
        AssertChosen(ProjectThenInitiative, BothChecks, observation);
    }

    [Theory]
    // No step takes the argument.
    [InlineData("using static N0.SExtensions;", "", "Load(42)", "- / CS1503", "Project V")]
    [InlineData("using static N0.SExtensions;", "", "Load(42)", "- / CS1503", "Project V", "Initiative V")]
    // The type of the argument is unknown.
    [InlineData("using static N0.SExtensions;", "", "Load(Unknown)", "- / CS0103", "Project V")]
    [InlineData("using static N0.SExtensions;", "", "Load(Unknown)", "- / CS0103", "Project V", "Initiative V")]
    // Several other steps take the argument.
    [InlineData(
        "using static N0.SExtensions;",
        "",
        "Load(Project)",
        "- / CS1503",
        "Initiative V",
        "Project V",
        "Entity V")]
    // An input of the other step takes the argument.
    [InlineData(
        "using N1; using static N0.SExtensions;",
        "",
        "Load(Project, 1)",
        "FOAM210, FOAM204 / CS1501",
        "Project V",
        "Entity A, int B")]
    [InlineData("using static N0.SExtensions;", "", "Load<int>(1)", "FOAM210 / CS0308", "Project V", "<T>T V")]
    // A method group has no arguments that could tell which step is meant.
    [InlineData(
        "using static N0.SExtensions;",
        "",
        "Flow.Ok(Initiative).Then(Load)",
        "- / CS0123, CS0411",
        "Project V",
        "Initiative V")]
    [InlineData(
        "using static N0.SExtensions;",
        "using static N1.SExtensions;",
        "Flow.Ok(Project).Then(Load)",
        "- / CS0123, CS0411",
        "Project V",
        "Initiative V")]
    // A namespace in the call says which step is meant.
    [InlineData("using N0;", "", "N0.S.Load(Initiative)", "- / CS1503", "Project V", "Initiative V")]
    // C# saw the step, but another method fits as well.
    [InlineData(
        "using static N0.SExtensions;\nusing static App.Members;",
        "",
        "Load(Text)",
        "- / CS0121",
        "string V",
        "Project V")]
    public async Task Analyze_Should_HintOnlyAtOneStepThatFits_When_CSharpRejectsTheCall(
        string outer,
        string inner,
        string body,
        string expected,
        params string[] overloads)
    {
        // arrange
        const string members = """

            namespace App
            {
                public static class Members
                {
                    public static Foam.IStep<string> Load(string value) => null!;
                }
            }
            """;
        var declarations = Declare(overloads, Layout.Classes, static _ => true);
        var test = new CompilationTest(OverloadObservation.Model + declarations + members);
        test.Add(DeclareCaller(body, "string", outer, inner), "Caller.cs");

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issues = await run.AnalyzeAsync();

        // assert
        var ids = issues.Length == 0 ? "-" : string.Join(", ", issues.Select(static issue => issue.Id));
        Assert.Equal(expected, $"{ids} / {string.Join(", ", ReadErrors(run))}");
    }

    [Fact]
    public async Task Analyze_Should_NotSuggestAnImport_When_AMemberOfTheCompositionHidesTheSteps()
    {
        // arrange
        const string body = "Ok(new Initiative(2, \"ann\")).Then(i => CanWrite(Session, i)).Map(_ => 1)";
        var test = new CompilationTest(WriteModel);
        test.Add(ProjectSteps, "Projects.cs");
        test.Add(InitiativeSteps, "Initiatives.cs");
        test.Add(
            DeclareCase(body, "using Initiatives; using static Projects.SExtensions;")
                .Replace(
                    "private IStep",
                    "private static Projects.S.CanWrite CanWrite(Session session, Project project) => default; private IStep",
                    StringComparison.Ordinal),
            "Case.cs");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(["CS1503"], ReadErrors(run));
    }

    [Fact]
    public async Task Analyze_Should_KeepTheUnexpectedOperation_When_AnotherCallFails()
    {
        // arrange
        const string helper = """

            namespace App
            {
                public static class Helper
                {
                    public static N0.S.Load Load(Model.SubProject value) => new(value);
                }
            }
            """;
        var test = new CompilationTest(
            OverloadObservation.Model + DeclareGroupedOverload(0, "Project V", Layout.Classes) + helper);
        test.Add(
            DeclareCaller(
                "Load(42).Then(_ => Load(Sub))",
                "string",
                "using static N0.SExtensions; using static App.Helper;"),
            "Caller.cs");

        // act
        var issue = Assert.Single(await test.Run(allowAuthoredErrors: true).AnalyzeAsync());

        // assert
        Assert.Equal("FOAM206", issue.Id);
        Assert.Contains(
            "'Load(Sub)' in 'global::App.Caller' binds to the wrong operation. "
                + "C# selects 'App.Helper.Load(Model.SubProject)', not 'N0.S.Load'. Qualify the intended target.",
            issue.GetMessage(),
            StringComparison.Ordinal);
    }

    // Foam does not see the output of another generator, but the final compilation has it.
    private const string OtherGenerator = """
        namespace Generated
        {
            public static class Json
            {
                public static Model.Project Project { get; } = new(1);
                public static Model.Initiative Initiative { get; } = new(2);
            }
        }
        """;

    [Theory]
    [InlineData(
        "Load(Generated.Json.Initiative)",
        "C# selects 'N1.SExtensions.Load(Model.Initiative)', not 'N0.S.Load'. "
            + "Foam cannot see the type of 'Generated.Json.Initiative' while it generates code. "
            + "Cast the argument to its type.",
        "Project V",
        "Initiative V")]
    [InlineData(
        "Load(number: 1, v: Generated.Json.Initiative)",
        "C# selects 'N1.SExtensions.Load(Model.Initiative, int)', not 'N0.S.Load'. "
            + "Foam cannot see the type of 'Generated.Json.Initiative' while it generates code. "
            + "Cast the argument to its type.",
        "Project V, int Number",
        "Initiative V, int Number")]
    [InlineData(
        "Load(Generated.Json.Initiative, 1)",
        "C# selects 'N1.SExtensions.Load(Model.Initiative, int)', not 'N0.S.Load'. "
            + "Foam cannot see the type of at least one argument while it generates code. "
            + "Cast the arguments to their types.",
        "Project V, long Number",
        "Initiative V, int Number")]
    public async Task Analyze_Should_RecommendACast_When_AnotherGeneratorDeclaresTheArgument(
        string body,
        string expected,
        params string[] overloads)
    {
        // arrange
        var test = CreateWithOtherGenerator(body, overloads);

        // act
        var issue = Assert.Single(await RunWithOtherGenerator(test).AnalyzeAsync());

        // assert
        Assert.Equal(
            (
                "FOAM206",
                $"'{body}' in 'global::App.Caller' binds to the wrong operation. {expected}"
                    + DiagnosticMessages.Docs("FOAM206")),
            (issue.Id, issue.GetMessage()));
    }

    [Fact]
    public async Task Analyze_Should_AcceptTheCast_When_AnotherGeneratorDeclaresTheArgument()
    {
        // arrange
        var test = CreateWithOtherGenerator(
            "Load((Initiative)Generated.Json.Initiative)",
            ["Project V", "Initiative V"]);

        // act
        var run = RunWithOtherGenerator(test);

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Empty(ReadErrors(run));
        Assert.Contains("N1.S.Load", run.GetSource("Foam.PlanNodes.App.Caller.0"), StringComparison.Ordinal);
    }

    private static CompilationTest CreateWithOtherGenerator(string body, string[] overloads)
    {
        var test = new CompilationTest(
            OverloadObservation.Model + Declare(overloads, Layout.Classes, static _ => true));
        test.Add(DeclareCaller(body, "string", Import(overloads.Length)), "Caller.cs");
        return test;
    }

    private static RunResult RunWithOtherGenerator(CompilationTest test)
    {
        var run = test.Run(allowAuthoredErrors: true);
        var tree = CSharpSyntaxTree.ParseText(
            OtherGenerator,
            (CSharpParseOptions)run.Output.SyntaxTrees[0].Options,
            "Json.g.cs",
            cancellationToken: TestContext.Current.CancellationToken);
        return run with { Output = run.Output.AddSyntaxTrees(tree) };
    }

    private static string ReadSite(Diagnostic issue)
        => issue
            .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(issue.Location.SourceSpan);

    private static string[] ReadErrors(RunResult run)
        => run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(static diagnostic => diagnostic.Id)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();
}
