using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class OverloadTests
{
    public enum HelperPlace
    {
        /// <summary>
        /// The helper is imported next to the step.
        /// </summary>
        Import,

        /// <summary>
        /// The import of the helper is inside the namespace, and hides the step.
        /// </summary>
        NearerImport,

        /// <summary>
        /// The composition declares the helper itself.
        /// </summary>
        Member
    }

    private const string ProjectStep = "Project V -> Project";
    private const string EntityHelper = "IStep<Entity> Load(object x)";

    private const string ReferencedWrapper = """

        namespace Library
        {
            public static partial class S
            {
                [Foam.Step] public sealed partial record Around<T>(Foam.IStep<T> Next)
                {
                    private Foam.IStep<T> Execute() => Next;
                }
            }
        }
        """;

    [Theory]
    // The helper is less specific than the step, in every form that takes over the type of the value.
    [InlineData(HelperInQuery, ProjectStep, EntityHelper, "N0.S.Load, project")]
    [InlineData(
        HelperInWhenAll + ".Then(a => S.Note(a))",
        ProjectStep,
        EntityHelper,
        "N0.S.Load, N0.S.Load, project11")]
    [InlineData(
        "Flow.Ok(Project).Then(Load).Map(a => a).Then(a => S.Note(Describe.It(a)))",
        ProjectStep,
        EntityHelper,
        "N0.S.Load, project")]
    [InlineData(
        "Load(Project).Then(a => a is { } b ? S.Note(Describe.It(b)) : S.Note(\"none\"))",
        ProjectStep,
        EntityHelper,
        "N0.S.Load, project")]
    [InlineData(
        "Library.S.Around(Load(Project)).Map(a => a).Then(a => S.Note(Describe.It(a)))",
        ProjectStep,
        EntityHelper,
        "N0.S.Load, project")]
    [InlineData(
        "Load(Project).Around().Map(a => a).Then(a => S.Note(Describe.It(a)))",
        ProjectStep,
        EntityHelper,
        "N0.S.Load, project")]
    // The helper does not take the argument.
    [InlineData(HelperInQuery, ProjectStep, "IStep<Entity> Load(Initiative x)", "N0.S.Load, project")]
    // C# prefers a method without type parameters.
    [InlineData(HelperInQuery, ProjectStep, "IStep<T> Load<T>(T x)", "N0.S.Load, project")]
    [InlineData(HelperInQuery, ProjectStep, "Entity Load(object x)", "N0.S.Load, project")]
    [InlineData(HelperInQuery, ProjectStep, "IStep<Entity> Load(this object x)", "N0.S.Load, project")]
    public async Task Link_Should_UseTheTypeOfTheStep_When_CSharpPrefersItToAHelper(
        string body,
        string step,
        string helper,
        string expected)
    {
        foreach (var layout in new[] { Layout.Classes, Layout.Referenced })
        {
            foreach (var plan in new[] { "Plan", "Plan.RewriteWithoutCompiledMethods()" })
            {
                // arrange
                var (test, library) = CreateBesideHelper(layout, body, step, helper, HelperPlace.Import);

                // act
                var observation = await OverloadObservation.ReadAsync(test, entry: Entry, library: library, plan: plan);

                // assert
                Assert.Equal(
                    (layout, plan, expected, OverloadObservation.None, OverloadObservation.None),
                    (layout, plan, observation.Ran, observation.FoamDiagnostics, observation.CSharpErrors));
            }
        }
    }

    [Theory]
    // C# picks the helper.
    [InlineData(
        HelperInQuery,
        "Entity V -> Project",
        "IStep<Entity> Load(Project x)",
        HelperPlace.Import,
        "FOAM206",
        "Load")]
    [InlineData(HelperInQuery, "Entity V -> Project", "IStep<T> Load<T>(T x)", HelperPlace.Import, "FOAM206", "Load")]
    [InlineData(HelperInQuery, ProjectStep, EntityHelper, HelperPlace.NearerImport, "FOAM206", "Load")]
    [InlineData(HelperInQuery, ProjectStep, EntityHelper, HelperPlace.Member, "FOAM206", "Load")]
    // C# finds no better one.
    [InlineData(HelperInQuery, ProjectStep, "IStep<Entity> Load(Project x)", HelperPlace.Import, "CS0121", "Load")]
    [InlineData(HelperInQuery, ProjectStep, "IStep<Project> Load(Project x)", HelperPlace.Import, "CS0121", "Load")]
    [InlineData(
        HelperInQuery,
        "IReadable V -> Project",
        "IStep<Entity> Load(IOwned x)",
        HelperPlace.Import,
        "CS0121",
        "Load")]
    [InlineData(
        "Flow.Ok(Project).Then(Load).Map(a => \"\")",
        ProjectStep,
        "IStep<Project> Load(Project x)",
        HelperPlace.Import,
        "CS0411",
        "Then")]
    public async Task Link_Should_StopTheBuild_When_CSharpDoesNotPreferTheOnlyStepToAHelper(
        string body,
        string step,
        string helper,
        HelperPlace place,
        string expected,
        string site)
    {
        foreach (var layout in new[] { Layout.Classes, Layout.Referenced })
        {
            // arrange
            var (test, library) = CreateBesideHelper(layout, body, step, helper, place);

            // act
            var run = test.Run(allowAuthoredErrors: true);
            IEnumerable<Diagnostic> issues =
            [
                .. await run.AnalyzeAsync(),
                .. run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            ];
            var observation = await OverloadObservation.ReadAsync(test, entry: Entry, library: library);

            // assert
            var issue = Assert.Single(
                issues,
                issue => issue.Id == expected && issue.Location.SourceTree?.FilePath == "Caller.cs");
            Assert.Equal(DiagnosticSeverity.Error, issue.Severity);
            Assert.Equal(
                site,
                issue
                    .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                    .ToString(issue.Location.SourceSpan));
            Assert.Equal(OverloadObservation.None, observation.Ran);
        }
    }

    private static (CompilationTest Test, RunResult? Library) CreateBesideHelper(
        Layout layout,
        string body,
        string step,
        string helper,
        HelperPlace place)
    {
        const string ImportHelper = "using static App.Helper;\n";
        var declaration = $"static {helper} => default!;";
        var steps = DeclareGroupedOverload(0, step, layout);
        var library = new CompilationTest(
            OverloadObservation.Model + ReferencedWrapper + (layout == Layout.Referenced ? steps : ""),
            "Library").Run();
        library.AssertValid();

        var test = new CompilationTest(
            "#nullable enable\nusing Foam;\nusing Model;\n"
                + (layout == Layout.Referenced ? "" : steps)
                + HelperWithTheStepName.Replace(
                    "public static Foam.IStep<Model.Entity> Load(object x) => null!;",
                    place == HelperPlace.Member ? "" : "public " + declaration,
                    StringComparison.Ordinal),
            reference: library.EmitReference());
        var caller = DeclareCaller(
            body,
            "string",
            "using Library;\nusing static N0.SExtensions;\n" + (place == HelperPlace.Import ? ImportHelper : ""),
            place == HelperPlace.NearerImport ? ImportHelper : "");
        if (place == HelperPlace.Member)
        {
            caller = caller.Replace(
                "private IStep<string> Execute()",
                $"internal {declaration}\n    private IStep<string> Execute()",
                StringComparison.Ordinal);
        }
        test.Add(caller, "Caller.cs");
        return (test, library);
    }
}
