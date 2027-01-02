using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class RequiredResultUseTests
{
    private const string Library = """
        using Foam;
        using static Foam.Flow;
        namespace Library;

        public sealed class Authorized;
        public sealed class Active;
        public sealed record Project(int Id);
        public sealed record Missing;
        public static partial class Projects
        {
            [Step] public sealed partial record GetById(int Id)
            {
                [return: Requires<Authorized>]
                private Result<Project> Execute() => Id == 0 ? Error(new Missing()) : Ok(new Project(Id));
            }

            [Step] public sealed partial record GetRelated([Requires<Active>] Project Project)
            {
                [return: Requires<Authorized>]
                private Project Execute() => Project;
            }

            [Step] public sealed partial record Check([Proves<Authorized>] Project Project)
            {
                private void Execute() { }
            }
        }

        public static partial class Operators
        {
            [Step] public sealed partial record OrNull<T>(IStep<T> Next) where T : class
            {
                private IStep<T?> Execute() => Next.Map(value => (T?)value).OrElse(_ => Ok<T?>(null));
            }
        }
        """;

    [Theory]
    [InlineData(false, "await executor.ExecuteAsync(Projects.GetById(id));", "Projects.GetById(id)")]
    [InlineData(true, "await executor.ExecuteAsync(Projects.GetById(id));", "Projects.GetById(id)")]
    [InlineData(false, "await Projects.GetById(id).RunAsync(context);", "Projects.GetById(id)")]
    [InlineData(false, "IStep<Project> step = Projects.GetById(id); _ = step;", "Projects.GetById(id)")]
    [InlineData(false, "_ = Operators.OrNull(Projects.GetById(id));", "Projects.GetById(id)")]
    [InlineData(
        false,
        "System.Func<int, Projects.GetById> make = ProjectsExtensions.GetById; _ = make;",
        "ProjectsExtensions.GetById")]
    [InlineData(false, "IStep<Project>[] steps = [Projects.GetById(id)]; _ = steps;", "Projects.GetById(id)")]
    [InlineData(false, "IStep<Project> Get() => Projects.GetById(id); _ = Get();", "Projects.GetById(id)")]
    [InlineData(false, "var step = GetStored(id); await executor.ExecuteAsync(step);", "step")]
    [InlineData(false, "await executor.ExecuteAsync(GetStored(id));", "GetStored(id)")]
    public async Task Analyze_Should_ReportFoam410_When_TheLookupBecomesRunnable(
        bool referenced,
        string body,
        string call)
    {
        // arrange
        var run = Caller(body, referenced).Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM410", call), (issue.Id, Span(issue)));
        Assert.Equal(
            $"'{call}' requires 'Library.Authorized' on its result. "
                + "Foam verifies this only in the Execute of a composition. "
                + "Call 'GetById' in a [Step] that checks the result, and run that step."
                + DiagnosticMessages.Docs("FOAM410"),
            issue.GetMessage());
    }

    [Fact]
    public async Task Analyze_Should_NameBothConditions_When_TheInputAndResultRequireChecks()
    {
        // arrange
        var run = Caller("await executor.ExecuteAsync(Projects.GetRelated(new Project(id)));").Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM410", issue.Id);
        Assert.Equal(
            "'Projects.GetRelated(new Project(id))' requires 'Library.Active' on input 'Project', "
                + "'Library.Authorized' on its result. Foam verifies this only in the Execute of a composition. "
                + "Call 'GetRelated' in a [Step] that meets its requirements and checks the result, and run that step."
                + DiagnosticMessages.Docs("FOAM410"),
            issue.GetMessage());
    }

    [Fact]
    public async Task Analyze_Should_ReportFoam410_When_AnEndpointReturnsTheLookup()
    {
        // arrange
        var test = new CompilationTest(Library, withAspNetCore: true);
        test.Add(
            """
            using Library;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;

            public static class Routes
            {
                public static void Map(IEndpointRouteBuilder app)
                    => app.MapGet("/projects/{id}", (int id) => Projects.GetById(id));
            }
            """,
            "Routes.cs");
        var run = test.Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM410", "Projects.GetById(id)"), (issue.Id, Span(issue)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_AllowDirectUse_When_TheTestAssumesTheResultCondition(bool referenced)
    {
        // arrange
        var run = Caller("await executor.ExecuteAsync(Projects.GetById(id).Assume<Authorized>());", referenced).Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_ReportFoam410_When_TheTestAssumesADifferentResultCondition(bool referenced)
    {
        // arrange
        var run = Caller("await executor.ExecuteAsync(Projects.GetById(id).Assume<Active>());", referenced).Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM410", issue.Id);
        Assert.Equal(
            "'Projects.GetById(id).Assume<Active>()' does not name 'Library.Authorized', which 'GetById' requires "
                + "on its result. If this test runs 'GetById' on its own, add '.Assume<Authorized>()'."
                + DiagnosticMessages.Docs("FOAM410"),
            issue.GetMessage());
    }

    [Theory]
    [InlineData("from project in Projects.GetById(Id) where Projects.Check(project) select project", "Project")]
    [InlineData("Operators.OrNull(Projects.GetById(Id).Do(project => Projects.Check(project)))", "Project?")]
    [InlineData("Projects.GetById(Id).Retry(On<Missing>(Recurs(1))).Do(project => Projects.Check(project))", "Project")]
    public async Task Analyze_Should_AllowDirectUse_When_TheOperationChecksTheLookup(string plan, string value)
    {
        // arrange
        var test = Caller("await executor.ExecuteAsync(new Read(id));");
        AddOperation(test, plan, value);
        var run = test.Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
    }

    [Fact]
    public async Task Analyze_Should_ReportFoam410_When_TheOperationForwardsTheResultCondition()
    {
        // arrange
        var test = Caller("await executor.ExecuteAsync(new Read(id));");
        AddOperation(test, "Projects.GetById(Id)", "Project", "[return: Requires<Authorized>]");
        var run = test.Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM410", "new Read(id)"), (issue.Id, Span(issue)));
    }

    [Fact]
    public async Task Analyze_Should_ReportFoam205_When_TheLookupIsStoredAsDataInAPlan()
    {
        // arrange
        var test = Caller("");
        AddOperation(test, "Ok(new IStep<Project>[] { Projects.GetById(Id) }).Map(_ => Id)", "int");
        var run = test.Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM205", "Projects.GetById(Id)"), (issue.Id, Span(issue)));
        Assert.Equal(
            "'Projects.GetById(Id)' creates an unexecuted step in 'Read'. "
                + "The step requires 'Library.Authorized' on its result. "
                + "Foam cannot check a step's conditions inside a value. "
                + "Call the step in the composition, check its result, and pass on the checked value instead."
                + DiagnosticMessages.Docs("FOAM205"),
            issue.GetMessage());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_IncludeTheStoredStepContract_When_AHandwrittenStepRequiresChecks(bool referenced)
    {
        // arrange
        const string manual = """
            using Foam;
            namespace Library;

            public sealed class Authorized;
            public sealed class Active;
            public sealed class Available;

            [StepContract(RequiresResult = [typeof(Authorized)])]
            public sealed class Manual : IStep<int>
            {
                public Manual() { }
                public Manual([Requires<Active>] int value) { }

                public IPlan<int> Plan => throw new System.NotSupportedException();
            }

            public static class Factories
            {
                [StepFactory]
                public static Manual Build([Requires<Available>] string name) => new();
            }
            """;
        const string source = """
            using Foam;
            using Library;

            public static class Worker
            {
                public static void Run(IStepExecutor executor, Manual stored) => _ = executor.ExecuteAsync(stored);
            }
            """;
        var test = referenced
            ? new CompilationTest(source, reference: new CompilationTest(manual, "Library").Run().EmitReference())
            : new CompilationTest(manual);
        if (!referenced)
        {
            test.Add(source, "Worker.cs");
        }
        var run = test.Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM410", issue.Id);
        var advice = referenced
            ? "Foam verifies this only in the Execute of a composition. "
                + "Call 'Manual' in a [Step] that meets its requirements and checks the result, and run that step."
            : "Foam does not read this handwritten step's contract in a composition in the same project. "
                + "Declare the step with '[Step]' or move it to a referenced project before composing the check.";
        Assert.Equal(
            "'stored' requires 'Library.Active' on input 'value', 'Library.Available' on input 'name', "
                + "'Library.Authorized' on its result. "
                + advice
                + DiagnosticMessages.Docs("FOAM410"),
            issue.GetMessage());
    }

    [Theory]
    [InlineData(
        "Stored",
        "Stored",
        "'Stored' in 'Read' requires 'Library.Authorized' on its result. "
            + "Foam checks the conditions of a step only where the composition calls it. ")]
    [InlineData(
        "Ok(new IStep<int>[] { new Manual() }).Map(_ => Id)",
        "new Manual()",
        "'new Manual()' creates an unexecuted step in 'Read'. The step requires 'Library.Authorized' on its result. "
            + "Foam cannot check a step's conditions inside a value. ")]
    public async Task Analyze_Should_ExplainTheContractLimit_When_ALocalHandwrittenStepIsStored(
        string plan,
        string site,
        string description)
    {
        // arrange
        var test = Caller("");
        test.Add(
            $$"""
            using Foam;
            using Library;
            using static Foam.Flow;

            [Step]
            public sealed partial record Read(int Id)
            {
                private static readonly Manual Stored = new();
                private IStep<int> Execute() => {{plan}};
            }

            [StepContract(RequiresResult = [typeof(Authorized)])]
            public sealed class Manual : IStep<int>
            {
                public IPlan<int> Plan => throw new System.NotSupportedException();
            }
            """,
            "Read.cs");

        // act
        var error = Assert.Single(await test.Run().AnalyzeAsync());

        // assert
        Assert.Equal(("FOAM205", site), (error.Id, Span(error)));
        Assert.Equal(
            description
                + "Foam does not read this handwritten step's contract in a composition in the same project. "
                + "Declare the step with '[Step]' or move it to a referenced project before composing the check."
                + DiagnosticMessages.Docs("FOAM205"),
            error.GetMessage());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_ReportFoam410_When_TheReferencedConditionCannotBeResolved(bool metadata)
    {
        // arrange
        var dependency = new CompilationTest("namespace Other; public sealed class Authorized;", "Conditions").Run();
        var library = new CompilationTest(
            """
            using Foam;
            namespace Library;

            [Step] public sealed partial record Load(int Id)
            {
                [return: Requires<Other.Authorized>]
                private int Execute() => Id;
            }
            """,
            "Library",
            reference: dependency.EmitReference()).Run();
        library.AssertValid();
        var test = new CompilationTest(
            """
            using Foam;
            using Library;

            public static class Worker
            {
                public static void Run(IStepExecutor executor) => _ = executor.ExecuteAsync(new Load(1));
            }
            """,
            reference: metadata ? library.EmitReference() : library.Output.ToMetadataReference());
        var run = test.Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM410", "new Load(1)"), (issue.Id, Span(issue)));
    }

    private static string Span(Diagnostic issue)
        => issue
            .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(issue.Location.SourceSpan);

    private static CompilationTest Caller(string body, bool referenced = false)
    {
        var source = $$"""
            using System.Threading.Tasks;
            using Foam;
            using Foam.Testing;
            using Library;
            using static Foam.Flow;

            public static class Worker
            {
                private static Projects.GetById GetStored(int id) => Projects.GetById(id);

                public static async Task Run(IStepExecutor executor, StepContext context, int id)
                {
                    await Task.CompletedTask;
                    {{body}}
                }
            }
            """;
        if (referenced)
        {
            var library = new CompilationTest(Library, "Library").Run().EmitReference();
            return new CompilationTest(source, "Consumer", library, withTesting: true, withResilience: true);
        }

        var test = new CompilationTest(Library, withTesting: true, withResilience: true);
        test.Add(source, "Worker.cs");
        return test;
    }

    private static void AddOperation(CompilationTest test, string plan, string value, string annotation = "")
        => test.Add(
            $$"""
            using Foam;
            using Foam.Resilience;
            using Library;
            using static Foam.Flow;
            using static Foam.Resilience.Schedule;

            [Step] public sealed partial record Read(int Id)
            {
                {{annotation}}
                private IStep<{{value}}> Execute() => {{plan}};
            }
            """,
            "Read.cs");
}
