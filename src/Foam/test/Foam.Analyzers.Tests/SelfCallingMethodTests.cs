using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A method outside a step returns a step and calls itself instead of the factory.
/// </summary>
public sealed class SelfCallingMethodTests
{
    private const string Steps = """
        using Foam;
        using static Foam.Flow;

        namespace Projects;

        public sealed record Project(int Id, string Name);

        public static partial class S
        {
            [Step]
            public sealed partial record RenameProject(int Id, string Name = "New")
            {
                private Result<Project> Execute() => Ok(new Project(Id, Name));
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
        }
        """;

    [Fact]
    public async Task Analyze_Should_NameBothRepairs_When_AMethodHasTheNameOfItsStep()
    {
        // arrange
        var test = Create(
            "public static S.RenameProject RenameProject(int id, string name) => RenameProject(id, name);");
        var renamed = Create("public static S.RenameProject Rename(int id, string name) => RenameProject(id, name);");
        var qualified = Create(
            "public static S.RenameProject RenameProject(int id, string name) => Projects.S.RenameProject(id, name);");

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM604", issue.Id);
        Assert.Equal(DiagnosticSeverity.Error, issue.Severity);
        Assert.Equal(
            "'ProjectMutations.RenameProject' calls itself and never creates the step 'RenameProject'. "
                + "Give the method another name, such as 'Rename', or write 'global::Projects.S.RenameProject(id, name)'."
                + DiagnosticMessages.Docs("FOAM604"),
            issue.GetMessage());
        Assert.Equal("RenameProject(id, name)", ReportedCode(issue));
        Assert.Equal("global::Projects.S.RenameProject", issue.Properties["foam.step"]);
        Assert.Equal("global::Projects.S.RenameProject(id, name)", issue.Properties["foam.fix"]);
        Assert.Equal("docs/diagnostics/foam604.md", issue.Properties["foam.docs"]);
        await AssertSilent(renamed);
        await AssertSilent(qualified);
    }

    [Theory]
    [InlineData(
        "public S.RenameProject RenameProject(int id, string name) => {0};",
        "RenameProject(id, name)",
        "global::Projects.S.RenameProject(id, name)")]
    [InlineData(
        "public S.RenameProject RenameProject(int id, string name) => {0};",
        "this.RenameProject(id, name)",
        "global::Projects.S.RenameProject(id, name)")]
    [InlineData(
        "public static S.RenameProject RenameProject(int id, string name) => {0};",
        "ProjectMutations.RenameProject(id, name)",
        "global::Projects.S.RenameProject(id, name)")]
    [InlineData(
        "public static S.RenameProject RenameProject(int id, string name) {{ return {0}; }}",
        "(RenameProject(id, name))",
        "global::Projects.S.RenameProject(id, name)")]
    [InlineData(
        "public static S.RenameProject RenameProject(int id, string name = \"New\") => {0};",
        "RenameProject(id)",
        "global::Projects.S.RenameProject(id)")]
    [InlineData(
        "public static async Task<S.RenameProject> RenameProject(int id, string name) => {0};",
        "await (RenameProject(id, name))",
        "global::Projects.S.RenameProject(id, name)")]
    [InlineData(
        "public static async ValueTask<S.RenameProject> RenameProject(int id, string name) {{ return {0}; }}",
        "await RenameProject(id, name)",
        "global::Projects.S.RenameProject(id, name)")]
    [InlineData(
        "public static Task<S.RenameProject> RenameProject(int id, string name) => {0};",
        "RenameProject(id, name)",
        "Task.FromResult(global::Projects.S.RenameProject(id, name))")]
    [InlineData(
        "public static S.Audited<T> Audited<T>(IStep<T> next) => {0};",
        "Audited<T>(next)",
        "global::Projects.S.Audited<T>(next)")]
    [InlineData(
        "public static partial S.RenameProject RenameProject(int id, string name); "
            + "public static partial S.RenameProject RenameProject(int id, string name) => {0};",
        "RenameProject(id, name)",
        "global::Projects.S.RenameProject(id, name)")]
    // The interface of the step.
    [InlineData(
        "public IStep<Project> RenameProject(int id, string name) {{ return {0}; }}",
        "this.RenameProject(id, name)",
        "global::Projects.S.RenameProject(id, name)")]
    [InlineData(
        "public static Task<IStep<Project>> RenameProject(int id, string name) => {0};",
        "RenameProject(id, name)",
        "Task.FromResult<IStep<Project>>(global::Projects.S.RenameProject(id, name))")]
    [InlineData(
        "public static async ValueTask<IStep<Project>> RenameProject(int id, string name) => {0};",
        "await RenameProject(id, name)",
        "global::Projects.S.RenameProject(id, name)")]
    [InlineData(
        "public static IStep<T> Audited<T>(IStep<T> next) => {0};",
        "Audited(next)",
        "global::Projects.S.Audited(next)")]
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
    [InlineData("Clients.Load")]
    [InlineData("IStep<int>")]
    public async Task Analyze_Should_NameTheGroup_When_TheMethodCallsItself(string returns)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Shop;
            namespace Api;

            public static class ClientQueries
            {
                public static {{returns}} Load(int id) => Load(id);
            }
            """);
        test.Add(
            """
            using Foam;
            namespace Shop;
            public static partial class Clients
            {
                [Step] public sealed partial record Load(int Id)
                {
                    private int Execute() => Id;
                }
            }
            """,
            "Clients.cs");

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());
        var fix = issue.Properties["foam.fix"]!;
        var source = run.Input.SyntaxTrees.Single(tree => tree.FilePath == "Steps.cs").ToString();
        test.Replace("Steps.cs", source.Replace("=> Load(id)", $"=> {fix}", StringComparison.Ordinal));

        // assert
        Assert.Equal("FOAM604", issue.Id);
        Assert.Equal("global::Shop.Clients.Load(id)", fix);
        await AssertSilent(test);
    }

    [Theory]
    // The record is visible, its factory is not imported.
    [InlineData("using Projects;")]
    // Only the factory is imported.
    [InlineData("using static Projects.SExtensions;")]
    [InlineData("global using static Projects.SExtensions;")]
    public async Task Analyze_Should_NameTheFactory_When_TheMethodReturnsTheInterfaceOfTheStep(string import)
    {
        // arrange
        var test = CreateApi(
            import,
            "public static IStep<Projects.Project> RenameProject(int id, string name) => RenameProject(id, name);");

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM604", issue.Id);
        Assert.Equal(
            "'ProjectMutations.RenameProject' calls itself and never creates the step 'RenameProject'. "
                + "Give the method another name, such as 'Rename', or write 'global::Projects.S.RenameProject(id, name)'."
                + DiagnosticMessages.Docs("FOAM604"),
            issue.GetMessage());
        Assert.Equal("RenameProject(id, name)", ReportedCode(issue));
        Assert.Equal("global::Projects.S.RenameProject", issue.Properties["foam.step"]);
        Assert.Equal("global::Projects.S.RenameProject(id, name)", issue.Properties["foam.fix"]);
    }

    [Theory]
    // No step is visible.
    [InlineData("", "Projects.Project", "int id, string name", "id, name")]
    // The step takes other arguments, or has another value.
    [InlineData("using static Projects.SExtensions;", "Projects.Project", "string name", "name")]
    [InlineData("using static Projects.SExtensions;", "int", "int id, string name", "id, name")]
    // Two steps fit.
    [InlineData(
        "using static Archive.SExtensions; using static Projects.SExtensions;",
        "Projects.Project",
        "int id, string name",
        "id, name")]
    public async Task Analyze_Should_NameNoFactory_When_TheStepIsNotKnown(
        string imports,
        string value,
        string parameters,
        string arguments)
    {
        // arrange
        var test = CreateApi(
            imports,
            $"public static IStep<{value}> RenameProject({parameters}) => RenameProject({arguments});");
        test.Add(
            """
            using Foam;
            using static Foam.Flow;

            namespace Archive;

            public static partial class S
            {
                [Step]
                public sealed partial record RenameProject(int Id, string Name)
                {
                    private Result<Projects.Project> Execute() => Ok(new Projects.Project(Id, Name));
                }
            }
            """,
            "Archive.cs");

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM604", issue.Id);
        Assert.Equal(
            "'ProjectMutations.RenameProject' calls itself and never creates a step. "
                + "Give the method another name, or use 'new' for a top-level step "
                + "or a qualified factory call for a grouped step."
                + DiagnosticMessages.Docs("FOAM604"),
            issue.GetMessage());
        Assert.Equal($"RenameProject({arguments})", ReportedCode(issue));
    }

    [Fact]
    public async Task Analyze_Should_SuggestNew_When_TheTopLevelStepsNamedArgumentDoesNotBind()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            namespace Projects;

            [Step] public sealed partial record Own(int N)
            {
                private int Execute() => N;
            }

            public static class Queries
            {
                public static Own Own(int n) => Own(n: n);
            }
            """);

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM604", issue.Id);
        Assert.Equal(
            "'Queries.Own' calls itself and never creates a step. "
                + "Give the method another name, or use 'new' for a top-level step "
                + "or a qualified factory call for a grouped step."
                + DiagnosticMessages.Docs("FOAM604"),
            issue.GetMessage());
    }

    [Theory]
    // The name has one word.
    [InlineData("public static S.Load Load(int id) => Load(id);", "global::Projects.S.Load(id)")]
    // The first word is taken.
    [InlineData(
        "public static S.RenameProject RenameProject(int id, string name) => RenameProject(id, name); "
            + "public static void Rename() { }",
        "global::Projects.S.RenameProject(id, name)")]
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
    [InlineData("public static S.RenameProject Rename(int id, string name) => RenameProject(id, name);")]
    [InlineData("public static S.RenameProject Rename(int id, string name) => Rename(id, name);")]
    [InlineData(
        "public static S.RenameProject RenameProject(int id) => RenameProject(id, \"New\"); "
            + "public static S.RenameProject RenameProject(int id, string name) => S.RenameProject(id, name);")]
    // The factory or the constructor.
    [InlineData("public static S.RenameProject RenameProject(int id, string name) => S.RenameProject(id, name);")]
    [InlineData("public static S.RenameProject RenameProject(int id, string name) => new(id, name);")]
    // The recursion can end.
    [InlineData(
        "public static S.RenameProject RenameProject(int id, string name) "
            + "=> id < 0 ? RenameProject(-id, name) : S.RenameProject(id, name);")]
    [InlineData(
        "public static S.RenameProject RenameProject(int id, string name) "
            + "{ if (id > 0) { return S.RenameProject(id, name); } return RenameProject(-id, name); }")]
    [InlineData(
        "public ProjectMutations Next { get; init; } = null!; "
            + "public virtual S.RenameProject RenameProject(int id, string name) => Next.RenameProject(id, name);")]
    // The interface of the step, with an overload, another object, another method or the factory.
    [InlineData(
        "public static IStep<Project> RenameProject(int id) => RenameProject(id, \"New\"); "
            + "public static IStep<Project> RenameProject(int id, string name) => S.RenameProject(id, name);")]
    [InlineData(
        "public ProjectMutations Next { get; init; } = null!; "
            + "public virtual IStep<Project> RenameProject(int id, string name) => Next.RenameProject(id, name);")]
    [InlineData("public static IStep<Project> Rename(int id, string name) => RenameProject(id, name);")]
    [InlineData("public static IStep<Project> RenameProject(int id, string name) => S.RenameProject(id, name);")]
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

                public static S.RenameProject RenameProject(int id, string name) => RenameProject(id, name);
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
            using static Projects.SExtensions;

            namespace Projects;

            public partial class ProjectMutations
            {
                {{members}}
            }
            """,
            "ProjectMutations.cs");
        return test;
    }

    // The method is in another namespace than the steps.
    private static CompilationTest CreateApi(string imports, string member)
    {
        var test = new CompilationTest(Steps);
        test.Add(
            $$"""
            {{imports}}
            using Foam;

            namespace Api;

            public static class ProjectMutations
            {
                {{member}}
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
