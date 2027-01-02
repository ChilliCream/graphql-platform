using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A Hot Chocolate resolver returns a step that cannot be a GraphQL field.
/// </summary>
public sealed class ResolverTests
{
    private const string Steps = """
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        using static Projects.S;
        using static Projects.SExtensions;

        namespace Projects;

        public sealed record Project(int Id);

        public static partial class S
        {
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

            [Step]
            public sealed partial record AuditedProject(IStep<Project> Next)
            {
                private IStep<Project> Execute() => Next;
            }

            [Step]
            public sealed partial record GetAuditedProject(int Id)
            {
                private IStep<Project> Execute() => Audited(GetProjectById(Id));
            }

            [Step]
            public sealed partial record GetProjects
            {
                private List<Project> Execute() => [new(1)];
            }

            [Step]
            public sealed partial record GetProjectsByIds(ImmutableArray<int> Ids)
            {
                private IStep<ImmutableArray<Project>> Execute() => ForEach(Ids, id => GetProjectById(id));
            }

            [Step]
            public sealed partial record Load<T>(int Id)
            {
                private List<T> Execute() => [];
            }

            [Step]
            public sealed partial record LoadProjects(int Id)
            {
                private IStep<List<Project>> Execute() => Load<Project>(Id);
            }
        }
        """;

    private const string GuardedSteps = """

        public sealed class Writable;
        public sealed class Active;
        public sealed class ProjectScope;

        public static partial class S
        {
            [Step]
            public sealed partial record CanWrite([Ensures<Writable>] Project Project)
            {
                private static bool IsWritable([Proves<Writable>] Project project) => project.Id > 0;

                private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new AccessDenied(Project.Id));
            }
        }

        public sealed record AccessDenied(int Id);

        public static partial class S
        {
            [Step]
            public readonly partial record struct Rename([Requires<Writable>] Project Project, string Name)
            {
                private Project Execute() => Project;
            }

            [Step]
            public sealed partial record RenameProject([Requires<Writable>] Project Project, string Name)
            {
                private IStep<Project> Execute() => Rename(Project, Name);
            }

            [Step]
            public sealed partial record RenameAfterCheck(Project Project, string Name)
            {
                private IStep<Project> Execute() => CanWrite(Project).Then(_ => Rename(Project, Name));
            }

            [Step]
            public sealed partial record LoadForRead(int Id)
            {
                [return: Requires<Active>]
                private Project Execute() => new(Id);
            }

            [Step, Requires<ProjectScope>]
            public readonly partial record struct LoadScoped(int Id)
            {
                private Project Execute() => new(Id);
            }

            [Step]
            public readonly partial record struct Update<T>([Requires(nameof(T))] Project Project)
            {
                private Project Execute() => Project;
            }

            [Step]
            public readonly partial record struct DeleteGuarded([Requires<Writable>] Project Project)
            {
                private Result<Unit> Execute() => Ok();
            }

            [Step, Requires<ProjectScope>]
            public readonly partial record struct Move(
                [Requires<Writable>, Requires<Active>] Project Source, [Requires<Writable>] Project Target)
            {
                private Project Execute() => Target;
            }
        }
        """;

    public static TheoryData<string, string, string, bool, bool> GuardedResolverCases
    {
        get
        {
            var rows = new TheoryData<string, string, string, bool, bool>();
            foreach (
                var (source, returned, step, generated) in new (string, string, string, bool)[]
                {
                    (
                        "[QueryType] public static partial class C { public static Rename Run(int id) => Rename(new(id), \"x\"); }",
                        "Rename",
                        "Rename",
                        true),
                    (
                        "[MutationType] public static partial class C { public static Rename Run(int id) => Rename(new(id), \"x\"); }",
                        "Rename",
                        "Rename",
                        true),
                    (
                        "public static class C { [Query] public static Rename Run(int id) => Rename(new(id), \"x\"); }",
                        "Rename",
                        "Rename",
                        true),
                    (
                        "public static class C { [Mutation] public static Rename Run(int id) => Rename(new(id), \"x\"); }",
                        "Rename",
                        "Rename",
                        true),
                    (
                        "[ObjectType<Project>] public static partial class C { public static Rename Run([Parent] Project project) => Rename(project, \"x\"); }",
                        "Rename",
                        "Rename",
                        true),
                    (
                        "[ObjectType<Project>] public static partial class C { [NodeResolver] public static Rename Run(int id) => Rename(new(id), \"x\"); }",
                        "Rename",
                        "Rename",
                        true),
                    (
                        "[QueryType] public static partial class C { public static Task<Rename> Run(int id) => Task.FromResult(Rename(new(id), \"x\")); }",
                        "Task<Rename>",
                        "Rename",
                        true),
                    (
                        "[QueryType] public static partial class C { public static ValueTask<Rename> Run(int id) => new(Rename(new(id), \"x\")); }",
                        "ValueTask<Rename>",
                        "Rename",
                        true),
                    (
                        "[QueryType] public static partial class C { public static Rename? Run(int id) => id > 0 ? Rename(new(id), \"x\") : null; }",
                        "Rename?",
                        "Rename",
                        false),
                    (
                        "[QueryType] public static partial class C { public static Task<Rename?> Run(int id) => Task.FromResult<Rename?>(Rename(new(id), \"x\")); }",
                        "Task<Rename?>",
                        "Rename",
                        false),
                    (
                        "[QueryType] public static partial class C { public static RenameProject? Run(int id) => id > 0 ? RenameProject(new(id), \"x\") : null; }",
                        "RenameProject?",
                        "RenameProject",
                        true),
                    (
                        "[QueryType] public static partial class C { public static Update<Writable> Run(int id) => Update<Writable>(new(id)); }",
                        "Update<Writable>",
                        "Update<Writable>",
                        false),
                    (
                        "[QueryType] public static partial class C { public static LoadScoped Run(int id) => LoadScoped(id); }",
                        "LoadScoped",
                        "LoadScoped",
                        true),
                    (
                        "[QueryType] public static partial class C { public static partial Rename Run(int id); public static partial Rename Run(int id) => Rename(new(id), \"x\"); }",
                        "Rename",
                        "Rename",
                        true),
                    (
                        "[MutationType] public static partial class C { public static Rename Run(int id) => Rename(new(id), \"x\").Assume<Writable>(); }",
                        "Rename",
                        "Rename",
                        true)
                })
            {
                rows.Add(source, returned, step, generated, false);
                rows.Add(source, returned, step, generated, true);
            }
            return rows;
        }
    }

    [Theory]
    [MemberData(nameof(GuardedResolverCases))]
    public async Task Analyze_Should_ReportTheReturnType_When_AResolverReturnsAGuardedStep(
        string source,
        string returned,
        string step,
        bool generated,
        bool reference)
    {
        // arrange
        var run = Create(source, withGuardedSteps: true, reference: reference).Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM410", issue.Id);
        Assert.Equal(DiagnosticSeverity.Error, issue.Severity);
        Assert.Equal(returned, ReportedCode(issue));
        Assert.Equal("Resolvers.cs", issue.Location.SourceTree!.FilePath);
        Assert.StartsWith($"'C.Run' returns '{step}', which requires ", issue.GetMessage(), StringComparison.Ordinal);
        Assert.DoesNotContain("Assume", issue.GetMessage(), StringComparison.Ordinal);
        Assert.Equal(
            generated,
            run.Result.GeneratedSources.Any(static file => file.HintName == "Foam.HotChocolate.g.cs"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_ReportFoam410_When_AResolverReturnsALookupThatRequiresACheck(bool reference)
    {
        // arrange
        var run = Create(
                """
                [QueryType] public static partial class C
                {
                    public static LoadForRead Run(int id) => LoadForRead(id);
                }
                """,
                withGuardedSteps: true,
                reference: reference)
            .Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM410", "LoadForRead"), (issue.Id, ReportedCode(issue)));
        Assert.Equal(
            "'C.Run' returns 'LoadForRead', which requires 'Projects.Active' on its result. "
                + "Hot Chocolate runs the step without checking its result. "
                + "Return a [Step] whose Execute calls 'LoadForRead' and checks the result."
                + DiagnosticMessages.Docs("FOAM410"),
            issue.GetMessage());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_NameEachInputAndScope_When_AResolverReturnsAStepWithSeveralRequirements(
        bool reference)
    {
        // arrange
        var run = Create(
                """
                [MutationType] public static partial class C
                {
                    public static Move Run(int id) => Move(new(id), new(id));
                }
                """,
                withGuardedSteps: true,
                reference: reference)
            .Run();

        // act
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM410", issue.Id);
        Assert.Equal(
            "'C.Run' returns 'Move', which requires the scope 'Projects.ProjectScope', "
                + "'Projects.Writable', 'Projects.Active' on input 'Source', 'Projects.Writable' on input 'Target'. "
                + "Hot Chocolate runs the step without proving its conditions. "
                + "Return a [Step] whose Execute establishes 'Projects.Writable', 'Projects.Active' and provides "
                + "the scope 'Projects.ProjectScope' before calling 'Move'. Do not remove the conditions from 'Move'."
                + DiagnosticMessages.Docs("FOAM410"),
            issue.GetMessage());
    }

    [Theory]
    [InlineData("DeleteGuarded Run(int id) => DeleteGuarded(new(id));", "FOAM606")]
    [InlineData("IStep<Project> Run(int id) => Rename(new(id), \"x\");", "FOAM607,FOAM410")]
    [InlineData("Rename Value => Rename(new(1), \"x\");", "FOAM607")]
    public async Task Analyze_Should_PreserveOtherDiagnostics_When_TheGuardedResolverHasAnotherIssue(
        string member,
        string expected)
    {
        // arrange
        var run = Create(
                $"[QueryType] public static partial class C {{ public static {member} }}",
                withGuardedSteps: true)
            .Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal(expected.Split(','), issues.Select(static issue => issue.Id));
        Assert.All(issues, issue => Assert.Equal("Resolvers.cs", issue.Location.SourceTree!.FilePath));
    }

    [Theory]
    [InlineData("", "FOAM608")]
    [InlineData("[Requires<Writable>]", "FOAM410")]
    public async Task Analyze_Should_PreferTheGuardedStepError_When_TheResolverCannotUseAnErrorType(
        string requirement,
        string expected)
    {
        // arrange
        var run = Create(
                $$"""
                [Obsolete] public sealed record OldFailure;

                [Obsolete, Step] public sealed partial record Read({{requirement}} Project Project)
                {
                    private Result<Project> Execute() => Error(new OldFailure());
                }

                [QueryType] public static partial class C
                {
                    [Obsolete] public static Read Run(int id) => new(new Project(id));
                }
                """,
                withGuardedSteps: true)
            .Run();

        // act
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal(expected, issue.Id);
        Assert.Equal("Read", ReportedCode(issue));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_StaySilent_When_TheResolverRunsACheckedOrUnguardedStep(bool reference)
        => await AssertSilent(
            Create(
                """
                [QueryType] public static partial class C
                {
                    public static RenameAfterCheck Checked(int id) => RenameAfterCheck(new(id), "x");
                    public static GetProjectById Unguarded(int id) => GetProjectById(id);
                    public static Project Value(int id) => new(id);
                    [GraphQLIgnore] public static Rename Ignored(int id) => Rename(new(id), "x");
                    [GreenDonut.DataLoader] public static Task<Rename> LoadAsync(int id)
                        => Task.FromResult(Rename(new(id), "x"));
                    private static Rename Helper(int id) => Rename(new(id), "x");
                }

                public static class HelperClass
                {
                    public static Rename Make(int id) => Rename(new(id), "x");
                }
                """,
                withGuardedSteps: true,
                reference: reference));

    [Fact]
    public async Task Analyze_Should_StaySilent_When_AnotherNodeResolverReplacesTheGuardedMethod()
        => await AssertSilent(
            Create(
                """
                [ObjectType<Project>] public static partial class C
                {
                    [NodeResolver] public static Rename First(int id) => Rename(new(id), "x");
                    [NodeResolver] public static GetProjectById Last(int id) => GetProjectById(id);
                }
                """,
                withGuardedSteps: true));

    [Fact]
    public async Task Analyze_Should_AskForAValue_When_AMutationReturnsAStepWithoutOne()
    {
        // arrange
        const string mutations =
            """
            using HotChocolate;
            using HotChocolate.Types;
            using static Projects.S;
            using static Projects.SExtensions;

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
        Assert.Equal("global::Projects.S.DeleteProject", issue.Properties["foam.step"]);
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
    // The missing value is the first thing to repair, so FOAM607 is silent.
    [InlineData("IStep<Unit>", "DeleteProject(id)", "IStep<Unit>")]
    [InlineData("NotifyOwner?", "NotifyOwner(id)", "NotifyOwner")]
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
    public async Task Analyze_Should_AskForAValue_When_APropertyReturnsAStepWithoutOne()
    {
        // arrange
        var test = Create(
            "[QueryType] public static partial class C { public static DeleteProject First => DeleteProject(1); }");

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM606", issue.Id);
        Assert.Equal("DeleteProject", ReportedCode(issue));
        Assert.StartsWith("'C.First' returns 'DeleteProject', which", issue.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "IStep<Project> GetProject(int id) => GetProjectById(id);",
        "IStep<Project>",
        "'IStep<Project>' does not list the errors of the step. "
            + "Return the step record itself, such as 'GetProjectById'.",
        "GetProjectById GetProject(int id) => GetProjectById(id);")]
    [InlineData(
        "Audited<Project> GetProject(int id) => Audited(GetProjectById(id));",
        "Audited<Project>",
        "'Audited<Project>' does not list the errors of its child. "
            + "Declare a [Step] whose Execute returns this expression, and return that step.",
        "GetAuditedProject GetProject(int id) => GetAuditedProject(id);")]
    [InlineData(
        "Load<Project> GetProject(int id) => Load<Project>(id);",
        "Load<Project>",
        "'Load<Project>' is a generic step. "
            + "Declare a [Step] without type parameters whose Execute returns this expression, and return that step.",
        "LoadProjects GetProject(int id) => LoadProjects(id);")]
    [InlineData(
        "GetProjectById? GetProject(int id) => id > 0 ? GetProjectById(id) : null;",
        "GetProjectById?",
        "The step can be null. Return a step in every case, and let the step decide that there is no value.",
        "GetProjectById GetProject(int id) => GetProjectById(id);")]
    [InlineData(
        "List<GetProjectById> GetProject(int id) => [GetProjectById(id)];",
        "List<GetProjectById>",
        "A field runs one step. Declare a [Step] that uses ForEach, and return that step.",
        "GetProjectsByIds GetProject(int id) => GetProjectsByIds([id]);")]
    [InlineData(
        "GetProjectById[] GetProject(int id) => [GetProjectById(id)];",
        "GetProjectById[]",
        "A field runs one step. Declare a [Step] that uses ForEach, and return that step.",
        "GetProjectsByIds GetProject(int id) => GetProjectsByIds([id]);")]
    public async Task Analyze_Should_NameTheCauseAndTheEdit_When_TheReturnTypeHidesTheStep(
        string member,
        string returned,
        string message,
        string repair)
    {
        // arrange
        var test = CreateQueries(member);
        var repaired = CreateQueries(repair);

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM607", issue.Id);
        Assert.Equal(DiagnosticSeverity.Error, issue.Severity);
        Assert.Equal(
            $"Foam cannot generate the field of 'ProjectQueries.GetProject'. {message}"
                + DiagnosticMessages.Docs("FOAM607"),
            issue.GetMessage());
        Assert.Equal(returned, ReportedCode(issue));
        await AssertSilent(repaired);
    }

    [Theory]
    [InlineData("AllProjects", "GetProjects GetAllProjects() => GetProjects();")]
    // The method would hide the factory with its own name.
    [InlineData("Projects", "GetProjects GetProjects() => global::Projects.S.GetProjects();")]
    public async Task Analyze_Should_WriteTheMethod_When_APropertyReturnsAStep(string property, string method)
    {
        // arrange
        var test = CreateQueries($"GetProjects {property} => GetProjects();");
        var repaired = CreateQueries(method);

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM607", issue.Id);
        Assert.Equal(
            $"Foam cannot generate the field of 'ProjectQueries.{property}'. Foam runs a step only from a method. "
                + $"Write 'public static {method}'."
                + DiagnosticMessages.Docs("FOAM607"),
            issue.GetMessage());
        Assert.Equal("GetProjects", ReportedCode(issue));
        Assert.Equal("public static " + method, issue.Properties["foam.fix"]);
        Assert.Equal("global::Projects.S.GetProjects", issue.Properties["foam.step"]);
        await AssertSilent(repaired);
    }

    [Fact]
    public async Task Analyze_Should_QualifyTheFactory_When_APropertyReturnsAGroupedStep()
    {
        // arrange
        const string property = "public static Clients.Write.GetClient Client => GetClient();";
        const string source = """
            using Foam;
            using HotChocolate.Types;
            using static Shop.Clients_WriteExtensions;
            namespace Shop;
            public static partial class Clients
            {
                public static partial class Write
                {
                    [Step] public sealed partial record GetClient
                    {
                        private int Execute() => 1;
                    }
                }
            }
            [QueryType]
            public static partial class Queries
            {
                public static Clients.Write.GetClient Client => GetClient();
            }
            """;
        var test = new CompilationTest(source, withHotChocolate: true);

        // act
        var issue = Assert.Single(await test.Run().AnalyzeAsync());
        var fix = issue.Properties["foam.fix"]!;

        // assert
        Assert.Equal("FOAM607", issue.Id);
        Assert.Equal(
            "public static Clients.Write.GetClient GetClient() => global::Shop.Clients.Write.GetClient();",
            fix);
        await AssertSilent(
            new CompilationTest(source.Replace(property, fix, StringComparison.Ordinal), withHotChocolate: true));
    }

    [Theory]
    [InlineData("[QueryType] public static partial class C { public static GetProjects All => GetProjects(); }")]
    [InlineData("[MutationType] public static partial class C { public static GetProjects All => GetProjects(); }")]
    [InlineData("public static class C { [Query] public static GetProjects All => GetProjects(); }")]
    [InlineData("public static class C { [Mutation] public static GetProjects All => GetProjects(); }")]
    public async Task Analyze_Should_AskForAMethod_When_APropertyOfAnyOperationReturnsAStep(string source)
    {
        // arrange
        var test = Create(source);

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM607", issue.Id);
        Assert.Equal(
            "Foam cannot generate the field of 'C.All'. Foam runs a step only from a method. "
                + "Write 'public static GetProjects GetAll() => GetProjects();'."
                + DiagnosticMessages.Docs("FOAM607"),
            issue.GetMessage());
    }

    [Theory]
    [InlineData("public static class C { [Query] public static {0} Run(int id) => {1}; }")]
    [InlineData("[MutationType] public static partial class C { public static {0} Run(int id) => {1}; }")]
    [InlineData("public static class C { [Mutation] public static {0} Run(int id) => {1}; }")]
    [InlineData(
        "[ObjectType<Project>] public static partial class C "
            + "{ public static {0} Run([Parent] Project project, int id) => {1}; }")]
    [InlineData(
        "[ObjectType<Project>] public static partial class C "
            + "{ [NodeResolver] public static {0} Run(int id) => {1}; }")]
    [InlineData("[QueryType] public partial class C { public {0} Run(int id) => {1}; }")]
    // The implementation part is not a second resolver.
    [InlineData(
        "[QueryType] public static partial class C "
            + "{ public static partial {0} Run(int id); public static partial {0} Run(int id) => {1}; }")]
    public async Task Analyze_Should_ReportTheInterface_When_AnyKindOfResolverReturnsIt(string source)
    {
        // arrange
        var test = Create(
            source
                .Replace("{0}", "IStep<Project>", StringComparison.Ordinal)
                .Replace("{1}", "GetProjectById(id)", StringComparison.Ordinal));

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM607", issue.Id);
        Assert.Equal("IStep<Project>", ReportedCode(issue));
        Assert.StartsWith(
            "Foam cannot generate the field of 'C.Run'. 'IStep<Project>' does not list the errors of the step. "
                + "Return the step record itself",
            issue.GetMessage(),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "Task<IStep<Project>> Run(int id) => Task.FromResult<IStep<Project>>(GetProjectById(id));",
        "'IStep<Project>' does not list the errors of the step. Return the step record itself.")]
    [InlineData(
        "ValueTask<IStep<Project>> Run(int id) => new(GetProjectById(id));",
        "'IStep<Project>' does not list the errors of the step. Return the step record itself.")]
    [InlineData(
        "IStep<Project>? Run(int id) { return GetProjectById(id); }",
        "'IStep<Project>' does not list the errors of the step. "
            + "Return the step record itself, such as 'GetProjectById'.")]
    [InlineData(
        "IStep Run(int id) => GetProjectById(id);",
        "'IStep' does not list the errors of the step. Return the step record itself, such as 'GetProjectById'.")]
    [InlineData(
        "IProjectStep Run(int id) => null!;",
        "'IProjectStep' does not list the errors of the step. Return the step record itself.")]
    [InlineData("Task<GetProjectById?> Run(int id) => null!;", "The step can be null.")]
    [InlineData("Task<List<GetProjectById>> Run(int id) => null!;", "A field runs one step.")]
    [InlineData("List<IStep<Project>> Run(int id) => null!;", "A field runs one step.")]
    [InlineData("IEnumerable<GetProjectById?> Run(int id) => null!;", "A field runs one step.")]
    [InlineData("IQueryable<GetProjects> Run(int id) => null!;", "A field runs one step.")]
    [InlineData("IAsyncEnumerable<Audited<Project>> Run(int id) => null!;", "A field runs one step.")]
    [InlineData("GetProjects[][] Run(int id) => null!;", "A field runs one step.")]
    [InlineData("Dictionary<string, GetProjects> Run(int id) => null!;", "A field runs one step.")]
    [InlineData("StepList Run(int id) => null!;", "A field runs one step.")]
    // The property has another cause that comes first.
    [InlineData("IStep<Project> Run => GetProjectById(1);", "'IStep<Project>' does not list the errors of the step.")]
    [InlineData(
        "Task<GetProjects> Run => Task.FromResult(GetProjects());",
        "Foam runs a step only from a method. "
            + "Write 'public static Task<GetProjects> GetRun() => Task.FromResult(GetProjects());'.")]
    [InlineData(
        "GetProjects Run { get; } = GetProjects();",
        "Foam runs a step only from a method. Write 'public static GetProjects GetRun() => GetProjects();'.")]
    [InlineData(
        "GetProjects Run { get { return GetProjects(); } }",
        "Foam runs a step only from a method. Write a method instead of the property.")]
    [InlineData(
        "GetProjects Run => GetProjects(); private static int GetRun() => 1;",
        "Foam runs a step only from a method. Write a method instead of the property.")]
    public async Task Analyze_Should_NameTheCause_When_TheStepIsHiddenInAnotherForm(string member, string message)
    {
        // arrange
        var test = CreateQueries(member);

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM607", issue.Id);
        Assert.StartsWith(
            $"Foam cannot generate the field of 'ProjectQueries.Run'. {message}",
            issue.GetMessage(),
            StringComparison.Ordinal);
    }

    [Theory]
    // Foam can run the step.
    [InlineData("GetProjects? Run(int id) => id > 0 ? GetProjects() : null;")]
    [InlineData("AuditedProject Run(int id) => AuditedProject(GetProjectById(id));")]
    [InlineData("Task<GetProjectById> Run(int id) => Task.FromResult(GetProjectById(id));")]
    // The member is no field.
    [InlineData("int Count => 1; [GraphQLIgnore] public static GetProjects AllProjects => GetProjects();")]
    [InlineData("int Count => 1; internal static GetProjects AllProjects => GetProjects();")]
    [InlineData("int Count => 1; [GraphQLIgnore] public static IStep<Project> Run(int id) => GetProjectById(id);")]
    // An attribute gives the field its type, and it can also run the step.
    [InlineData("int Count => 1; [RunStep] public static IStep<Project> Run(int id) => GetProjectById(id);")]
    [InlineData("int Count => 1; [RunStep] public static GetProjects AllProjects => GetProjects();")]
    [InlineData(
        "int Count => 1; [GraphQLType<ListType<ObjectType<Project>>>] "
            + "public static List<GetProjectById> Run(int id) => [GetProjectById(id)];")]
    // Hot Chocolate treats a class that only implements IEnumerable<T> as an object.
    [InlineData("StepCatalog Run(int id) => new();")]
    public async Task Analyze_Should_StaySilent_When_TheFieldCanWork(string member)
        => await AssertSilent(CreateQueries(member));

    [Theory]
    [InlineData("IStep<Project> Run(int id) => GetProjectById(id);")]
    [InlineData("Audited<Project> Run(int id) => Audited(GetProjectById(id));")]
    [InlineData("List<GetProjectById> Run(int id) => [GetProjectById(id)];")]
    [InlineData("GetProjects AllProjects => GetProjects();")]
    public async Task Analyze_Should_StaySilent_When_TheClassIsNoGraphQLType(string member)
        => await AssertSilent(Create($"public static partial class C {{ public static {member} }}"));

    [Fact]
    public async Task Analyze_Should_ReportTheReturnType_When_TheStepIsReferenced()
    {
        // arrange
        var reference = new CompilationTest(Steps, "Domain").Run().EmitReference();
        var test = new CompilationTest(
            """
            using HotChocolate.Types;
            using Projects;
            using static Projects.S;
            using static Projects.SExtensions;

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
            using static Projects.S;
            using static Projects.SExtensions;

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

    // The member stands behind 'public static'.
    private static CompilationTest CreateQueries(string member)
        => Create(
            $$"""
            [QueryType]
            public static partial class ProjectQueries
            {
                public static {{member}}
            }

            public interface IProjectStep : IStep<Project>;

            public sealed class StepList : List<GetProjectById>;

            public sealed class StepCatalog : IEnumerable<GetProjectById>
            {
                public string Name => "catalog";

                IEnumerator<GetProjectById> IEnumerable<GetProjectById>.GetEnumerator()
                {
                    yield break;
                }

                IEnumerator IEnumerable.GetEnumerator()
                {
                    yield break;
                }
            }

            [AttributeUsage(AttributeTargets.Method | AttributeTargets.Property)]
            public sealed class RunStepAttribute : ObjectFieldDescriptorAttribute
            {
                protected override void OnConfigure(
                    IDescriptorContext context,
                    IObjectFieldDescriptor descriptor,
                    MemberInfo? member)
                    => descriptor.Type<ObjectType<Project>>();
            }
            """);

    private static CompilationTest Create(string source, bool withGuardedSteps = false, bool reference = false)
    {
        var steps = withGuardedSteps ? Steps + GuardedSteps : Steps;
        var test = reference
            ? new CompilationTest(
                "",
                reference: new CompilationTest(steps, "Domain").Run().EmitReference(),
                withHotChocolate: true,
                withTesting: withGuardedSteps)
            : new CompilationTest(steps, withHotChocolate: true, withTesting: withGuardedSteps);
        test.Add(
            $$"""
            using System;
            using System.Collections;
            using System.Collections.Generic;
            using System.Linq;
            using System.Reflection;
            using System.Threading.Tasks;
            using Foam;
            {{(withGuardedSteps ? "using Foam.Testing;" : "")}}
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Descriptors;
            using HotChocolate.Types.Relay;
            using static Foam.Flow;
            using static Projects.S;
            using static Projects.SExtensions;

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
