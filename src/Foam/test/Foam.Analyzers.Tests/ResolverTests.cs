using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A Hot Chocolate resolver returns a step that cannot be a GraphQL field.
/// </summary>
public sealed class ResolverTests
{
    private const string Steps = """
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        using static Projects.Steps;

        namespace Projects;

        public sealed record Project(int Id);

        [Step]
        public readonly partial record struct GetProjectById(int Id)
        {
            private Project Execute() => new(Id);
        }

        [Step]
        public sealed partial record DeleteProject(int Id)
        {
            private Result<Unit> Execute() => Ok();
        }

        [Step]
        public readonly partial record struct NotifyOwner(int Id)
        {
            private async Task Execute() => await Task.Yield();
        }

        [Step]
        public sealed partial record CloseProject(int Id)
        {
            private IStep<Unit> Execute() => DeleteProject(Id).Then(NotifyOwner(Id));
        }

        [Step]
        public sealed partial record Audited<T>(IStep<T> Next)
        {
            private IStep<T> Execute() => Next;
        }
        """;

    [Fact]
    public async Task Analyze_Should_AskForAValue_When_AMutationReturnsAStepWithoutOne()
    {
        // arrange
        const string mutations =
            """
            using HotChocolate;
            using HotChocolate.Types;
            using static Projects.Steps;

            namespace Projects;

            [MutationType]
            public static partial class ProjectMutations
            {
                [GraphQLName("deleteProject")]
                public static DeleteProject Delete(int id) => DeleteProject(id);
            }
            """;
        var test = new CompilationTest(Steps, withHotChocolate: true);
        test.Add(mutations, "ProjectMutations.cs");
        var repaired = new CompilationTest(
            Steps
                .Replace(
                    "Result<Unit> Execute() => Ok()",
                    "Result<Project> Execute() => Ok(new Project(Id))",
                    StringComparison.Ordinal)
                .Replace(
                    ".Then(NotifyOwner(Id))",
                    ".Then(project => NotifyOwner(project.Id))",
                    StringComparison.Ordinal),
            withHotChocolate: true);
        repaired.Add(mutations, "ProjectMutations.cs");

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM606", issue.Id);
        Assert.Equal(DiagnosticSeverity.Error, issue.Severity);
        Assert.Equal(
            "'ProjectMutations.Delete' returns 'DeleteProject', which has no value. A GraphQL field needs one. "
                + "Return a value from the step, such as the deleted entity or its id."
                + DiagnosticMessages.Docs("FOAM606"),
            issue.GetMessage());
        Assert.Equal("DeleteProject", ReportedCode(issue));
        Assert.Equal("global::Projects.DeleteProject", issue.Properties["foam.step"]);
        Assert.Equal("docs/diagnostics/foam606.md", issue.Properties["foam.docs"]);
        await AssertSilent(repaired);
    }

    [Theory]
    [InlineData("[QueryType] public static partial class C { public static {0} Run(int id) => {1}; }")]
    [InlineData("public static class C { [Query] public static {0} Run(int id) => {1}; }")]
    [InlineData("[MutationType] public static partial class C { public static {0} Run(int id) => {1}; }")]
    [InlineData("public static class C { [Mutation] public static {0} Run(int id) => {1}; }")]
    [InlineData(
        "[ObjectType<Project>] public static partial class C "
            + "{ public static {0} Run([Parent] Project project) => {2}; }")]
    [InlineData(
        "[ObjectType<Project>] public static partial class C "
            + "{ [NodeResolver] public static {0} Run(int id) => {1}; }")]
    // The implementation part is not a second resolver.
    [InlineData(
        "[QueryType] public static partial class C "
            + "{ public static partial {0} Run(int id); public static partial DeleteProject Run(int id) => {1}; }")]
    public async Task Analyze_Should_ReportTheReturnType_When_AResolverReturnsAStepWithoutAValue(string source)
    {
        // arrange
        var test = Create(
            source
                .Replace("{0}", "DeleteProject", StringComparison.Ordinal)
                .Replace("{1}", "DeleteProject(id)", StringComparison.Ordinal)
                .Replace("{2}", "DeleteProject(project.Id)", StringComparison.Ordinal));

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM606", issue.Id);
        Assert.Equal("DeleteProject", ReportedCode(issue));
        Assert.StartsWith("'C.Run' returns 'DeleteProject', which", issue.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Task<DeleteProject>", "Task.FromResult(DeleteProject(id))", "DeleteProject")]
    [InlineData("ValueTask<DeleteProject>", "new(DeleteProject(id))", "DeleteProject")]
    // An asynchronous leaf that returns nothing, and a composition.
    [InlineData("NotifyOwner", "NotifyOwner(id)", "NotifyOwner")]
    [InlineData("CloseProject", "CloseProject(id)", "CloseProject")]
    [InlineData("Audited<Unit>", "Audited(DeleteProject(id))", "Audited<Unit>")]
    public async Task Analyze_Should_NameTheStep_When_ItIsReturnedInAnotherForm(
        string returned,
        string expression,
        string step)
    {
        // arrange
        var test = Create(
            $$"""
            [QueryType]
            public static partial class C
            {
                public static {{returned}} Run(int id) => {{expression}};
            }
            """);

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM606", issue.Id);
        Assert.Equal(returned, ReportedCode(issue));
        Assert.StartsWith($"'C.Run' returns '{step}', which", issue.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Analyze_Should_ReportTheReturnType_When_TheStepIsReferenced()
    {
        // arrange
        var reference = new CompilationTest(Steps, "Domain").Run().EmitReference();
        var test = new CompilationTest(
            """
            using HotChocolate.Types;
            using Projects;
            using static Projects.Steps;

            namespace Api;

            [MutationType]
            public static partial class ProjectMutations
            {
                public static DeleteProject Delete(int id) => DeleteProject(id);

                public static GetProjectById Load(int id) => GetProjectById(id);
            }
            """,
            reference: reference,
            withHotChocolate: true);

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM606", issue.Id);
        Assert.Equal("DeleteProject", ReportedCode(issue));
    }

    [Theory]
    // The step has a value.
    [InlineData(
        "[QueryType] public static partial class C "
            + "{ public static GetProjectById Run(int id) => GetProjectById(id); }")]
    [InlineData(
        "[MutationType] public static partial class C "
            + "{ public static GetProjectById Run(int id) => GetProjectById(id); }")]
    [InlineData(
        "[QueryType] public static partial class C "
            + "{ public static Audited<Project> Run(int id) => Audited(GetProjectById(id)); }")]
    // The method is no resolver.
    [InlineData("public static class C { public static DeleteProject Run(int id) => DeleteProject(id); }")]
    [InlineData(
        "[QueryType] public static partial class C "
            + "{ internal static DeleteProject Run(int id) => DeleteProject(id); }")]
    [InlineData(
        "[QueryType] public static partial class C "
            + "{ [GraphQLIgnore] public static DeleteProject Run(int id) => DeleteProject(id); }")]
    [InlineData(
        "[MutationType] public static partial class C "
            + "{ [Subscribe(With = nameof(Run))] public static int Count() => 1; "
            + "public static DeleteProject Run(int id) => DeleteProject(id); }")]
    // The return type is no step.
    [InlineData("[QueryType] public static partial class C { public static int Run(int id) => id; }")]
    public async Task Analyze_Should_StaySilent_When_NoFieldLacksAValue(string source)
        => await AssertSilent(Create(source));

    [Fact]
    public async Task Analyze_Should_StaySilent_When_TheProjectDoesNotReferenceHotChocolate()
    {
        // arrange
        var test = new CompilationTest(Steps);
        test.Add(
            """
            using HotChocolate.Types;
            using static Projects.Steps;

            namespace HotChocolate.Types
            {
                public sealed class MutationTypeAttribute : System.Attribute;
            }

            namespace Projects
            {
                [MutationType]
                public static partial class ProjectMutations
                {
                    public static DeleteProject Delete(int id) => DeleteProject(id);
                }
            }
            """,
            "ProjectMutations.cs");

        // act & assert
        await AssertSilent(test);
    }

    [Theory]
    // The value of a rejected declaration is unknown.
    [InlineData("public sealed record Broken { private Result<Unit> Execute() => Ok(); }", "FOAM101")]
    [InlineData("public sealed partial record Broken { }", "FOAM102")]
    // The body is wrong, and its repair does not give the step a value.
    [InlineData(
        "public sealed partial record Broken "
            + "{ private IStep<Unit> Execute() { var id = 1; return DeleteProject(id); } }",
        "FOAM211",
        "FOAM606")]
    [InlineData(
        "public sealed partial record Broken { private Result<Unit> Execute() { var result = Ok(); return result; } }",
        "FOAM301",
        "FOAM606")]
    public async Task Analyze_Should_ReportOnlyAKnownValue_When_FoamRejectsTheStep(
        string step,
        params string[] expected)
    {
        // arrange
        var test = Create(
            $$"""
            [Step] {{step}}

            [MutationType]
            public static partial class C
            {
                public static Broken Run() => new();
            }
            """);

        // act
        var issues = await test.Run(allowAuthoredErrors: true).AnalyzeAsync();

        // assert
        Assert.Equal(expected, issues.Select(static issue => issue.Id));
    }

    private static CompilationTest Create(string source)
    {
        var test = new CompilationTest(Steps, withHotChocolate: true);
        test.Add(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Relay;
            using static Foam.Flow;
            using static Projects.Steps;

            namespace Projects;

            {{source}}
            """,
            "Resolvers.cs");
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
