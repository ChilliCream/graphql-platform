using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A method outside a step has the name of the step it returns and calls itself instead of the factory.
/// </summary>
public sealed class SelfCallingMethodTests
{
    private const string Steps = """
        using Foam;
        using static Foam.Flow;

        namespace Projects;

        [Step]
        public sealed partial record RenameProject(int Id, string Name = "New")
        {
            private Result<string> Execute() => Ok(Name);
        }

        [Step]
        public sealed partial record Load(int Id)
        {
            private Result<int> Execute() => Ok(Id);
        }

        [Step]
        public sealed partial record Audited<T>(IStep<T> Next)
        {
            private IStep<T> Execute() => Next;
        }
        """;

    [Fact]
    public async Task Analyze_Should_NameBothRepairs_When_AMethodHasTheNameOfItsStep()
    {
        // arrange
        var test = Create("public static RenameProject RenameProject(int id, string name) => RenameProject(id, name);");
        var renamed = Create("public static RenameProject Rename(int id, string name) => RenameProject(id, name);");
        var qualified = Create(
            "public static RenameProject RenameProject(int id, string name) => Projects.Steps.RenameProject(id, name);");

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM604", issue.Id);
        Assert.Equal(DiagnosticSeverity.Error, issue.Severity);
        Assert.Equal(
            "'ProjectMutations.RenameProject' calls itself and never creates the step 'RenameProject'. "
                + "Give the method another name, such as 'Rename', or write 'Projects.Steps.RenameProject(id, name)'."
                + DiagnosticMessages.Docs("FOAM604"),
            issue.GetMessage());
        Assert.Equal("RenameProject(id, name)", ReportedCode(issue));
        Assert.Equal("global::Projects.RenameProject", issue.Properties["foam.step"]);
        Assert.Equal("Projects.Steps.RenameProject(id, name)", issue.Properties["foam.fix"]);
        Assert.Equal("docs/diagnostics/foam604.md", issue.Properties["foam.docs"]);
        await AssertSilent(renamed);
        await AssertSilent(qualified);
    }

    [Theory]
    [InlineData(
        "public RenameProject RenameProject(int id, string name) => {0};",
        "RenameProject(id, name)",
        "Projects.Steps.RenameProject(id, name)")]
    [InlineData(
        "public RenameProject RenameProject(int id, string name) => {0};",
        "this.RenameProject(id, name)",
        "Projects.Steps.RenameProject(id, name)")]
    [InlineData(
        "public static RenameProject RenameProject(int id, string name) => {0};",
        "ProjectMutations.RenameProject(id, name)",
        "Projects.Steps.RenameProject(id, name)")]
    [InlineData(
        "public static RenameProject RenameProject(int id, string name) {{ return {0}; }}",
        "(RenameProject(id, name))",
        "Projects.Steps.RenameProject(id, name)")]
    [InlineData(
        "public static RenameProject RenameProject(int id, string name = \"New\") => {0};",
        "RenameProject(id)",
        "Projects.Steps.RenameProject(id)")]
    [InlineData(
        "public static async Task<RenameProject> RenameProject(int id, string name) => {0};",
        "await (RenameProject(id, name))",
        "Projects.Steps.RenameProject(id, name)")]
    [InlineData(
        "public static async ValueTask<RenameProject> RenameProject(int id, string name) {{ return {0}; }}",
        "await RenameProject(id, name)",
        "Projects.Steps.RenameProject(id, name)")]
    [InlineData(
        "public static Task<RenameProject> RenameProject(int id, string name) => {0};",
        "RenameProject(id, name)",
        "Task.FromResult(Projects.Steps.RenameProject(id, name))")]
    [InlineData(
        "public static Audited<T> Audited<T>(IStep<T> next) => {0};",
        "Audited<T>(next)",
        "Projects.Steps.Audited<T>(next)")]
    [InlineData(
        "public static partial RenameProject RenameProject(int id, string name); "
            + "public static partial RenameProject RenameProject(int id, string name) => {0};",
        "RenameProject(id, name)",
        "Projects.Steps.RenameProject(id, name)")]
    public async Task Analyze_Should_ReportTheReturnedCall_When_ItBindsToTheMethodItself(
        string member,
        string call,
        string fix)
    {
        // arrange
        var test = Create(string.Format(null, member, call));

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM604", issue.Id);
        Assert.Equal(call, ReportedCode(issue));
        Assert.Equal(fix, issue.Properties["foam.fix"]);
        Assert.Contains($"or write '{fix}'.", issue.GetMessage(), StringComparison.Ordinal);

        // The suggested code replaces the reported code.
        var repaired = Create(string.Format(null, member, fix)).Run();
        Assert.DoesNotContain(
            repaired.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Empty(await repaired.AnalyzeAsync());
    }

    [Theory]
    // The name has one word.
    [InlineData("public static Load Load(int id) => Load(id);", "Projects.Steps.Load(id)")]
    // The first word is taken.
    [InlineData(
        "public static RenameProject RenameProject(int id, string name) => RenameProject(id, name); "
            + "public static void Rename() { }",
        "Projects.Steps.RenameProject(id, name)")]
    public async Task Analyze_Should_SuggestNoName_When_TheFirstWordOfTheStepIsNotFree(string members, string fix)
    {
        // act
        var issue = Assert.Single(await Create(members).Run().AnalyzeAsync());

        // assert
        Assert.Contains(
            $" Give the method another name, or write '{fix}'. ",
            issue.GetMessage(),
            StringComparison.Ordinal);
    }

    [Theory]
    // Another name, or an overload.
    [InlineData("public static RenameProject Rename(int id, string name) => RenameProject(id, name);")]
    [InlineData("public static RenameProject Rename(int id, string name) => Rename(id, name);")]
    [InlineData(
        "public static RenameProject RenameProject(int id) => RenameProject(id, \"New\"); "
            + "public static RenameProject RenameProject(int id, string name) => Steps.RenameProject(id, name);")]
    // The factory or the constructor.
    [InlineData("public static RenameProject RenameProject(int id, string name) => Steps.RenameProject(id, name);")]
    [InlineData("public static RenameProject RenameProject(int id, string name) => new(id, name);")]
    // The recursion can end.
    [InlineData(
        "public static RenameProject RenameProject(int id, string name) "
            + "=> id < 0 ? RenameProject(-id, name) : Steps.RenameProject(id, name);")]
    [InlineData(
        "public static RenameProject RenameProject(int id, string name) "
            + "{ if (id > 0) { return Steps.RenameProject(id, name); } return RenameProject(-id, name); }")]
    [InlineData(
        "public ProjectMutations Next { get; init; } = null!; "
            + "public virtual RenameProject RenameProject(int id, string name) => Next.RenameProject(id, name);")]
    // No step.
    [InlineData("public static int Count(int id) => Count(id);")]
    [InlineData("public sealed record Item(int Id); public static Item GetItem(int id) => GetItem(id);")]
    [InlineData("public static Task<int> Count(int id) => Count(id);")]
    public async Task Analyze_Should_StaySilent_When_TheMethodDoesNotHideItsStep(string members)
        => await AssertSilent(Create(members));

    [Fact]
    public async Task Analyze_Should_StaySilent_When_TheMethodIsInsideAStep()
    {
        // arrange
        var test = Create("");
        test.Add(
            """
            using Foam;
            using static Foam.Flow;

            namespace Projects;

            [Step]
            public sealed partial record CountProjects(int Id)
            {
                private Result<int> Execute() => Ok(Id);

                public static RenameProject RenameProject(int id, string name) => RenameProject(id, name);
            }
            """,
            "CountProjects.cs");

        // act & assert
        await AssertSilent(test);
    }

    private static CompilationTest Create(string members)
    {
        var test = new CompilationTest(Steps);
        test.Add(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            using static Projects.Steps;

            namespace Projects;

            public partial class ProjectMutations
            {
                {{members}}
            }
            """,
            "ProjectMutations.cs");
        return test;
    }

    private static string ReportedCode(Diagnostic issue)
        => issue
            .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(issue.Location.SourceSpan);

    private static async Task AssertSilent(CompilationTest test)
    {
        var run = test.Run();
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }
}
