using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class GuardedStepUseTests
{
    private const string Imports = """
        using System;
        using System.Collections.Immutable;
        using System.Linq;
        using System.Threading.Tasks;
        using Foam;
        using Foam.Resilience;
        using Foam.Testing;
        using Projects;
        using static Foam.Flow;
        using static Foam.Resilience.Schedule;
        using static Projects.SExtensions;
        """;

    private const string ProjectModel = """
        using System.Runtime.CompilerServices;
        using Foam;
        using static Foam.Flow;

        [assembly: InternalsVisibleTo("Consumer")]
        namespace Projects;

        public sealed class Writable;
        public sealed class Active;
        public sealed class AuditScope;
        public sealed record Project(int Id, string Name);
        public sealed record NameTaken(string Name);

        """;

    private const string Records = """
        [Step] public sealed partial record CanWrite([Ensures<Writable>] Project Project)
        {
            private static bool IsWritable([Proves<Writable>] Project project) => true;

            private IStep<Unit> Execute() => IsWritable(Project) ? Flow.Ok() : Flow.Error("unchecked");
        }

        [Step] public readonly partial record struct Rename([Requires<Writable>] Project Project, string Name)
        {
            private Result<Project> Execute()
                => Name == "taken" ? Error(new NameTaken(Name)) : Ok(Project with { Name = Name });
        }

        [Step] public sealed partial record RenameTwice([Requires<Writable>] Project Project)
        {
            private IStep<Project> Execute() => from renamed in Rename(Project, "x") select renamed;
        }

        [Step, Requires<AuditScope>]
        public readonly partial record struct ReadAudited(string Name) { private string Execute() => Name; }

        [Step] public readonly partial record struct ReadScope
        {
            private AuditScope Execute([Scoped] AuditScope scope) => scope;
        }

        [Step, Requires<AuditScope>]
        public sealed partial record AuditedWrite([Requires<Writable>] Project Project)
        {
            private IStep<Project> Execute() => Rename(Project, "x");
        }

        [Step] public sealed partial record Pass<T>(IStep<T> Next) { private IStep<T> Execute() => Next; }
        [Step] public sealed partial record Guard<T>(IStep<T> Next, [Requires<Writable>] Project Project)
        {
            private IStep<T> Execute() => Next;
        }

        [Step] public readonly partial record struct Echo<T>([Requires<Writable>] T Value)
        {
            private T Execute() => Value;
        }

        [Step] public readonly partial record struct Checked<T, TCondition>([Requires(nameof(TCondition))] T Value)
        {
            private T Execute() => Value;
        }

        [Step] internal readonly partial record struct Secret([Requires<Writable>] int Value)
        {
            private int Execute() => Value;
        }

        [Step] public readonly partial record struct Move(
            [Requires<Writable>] Project From, [Requires<Writable>] Project To)
        {
            private int Execute() => To.Id - From.Id;
        }
        """;

    // Qualified method groups select the nested type on the grouped facade.
    private const string LegacySteps = "using static Projects.Steps;\n" + ProjectModel + "\n" + Records;

    private static readonly string s_groupedSteps =
        ProjectModel
        + "\npublic static partial class S {\n"
        + Records.Replace("Rename(Project,", "S.Rename(Project,", StringComparison.Ordinal)
        + "\n}";

    [Fact]
    public async Task Analyze_Should_ReportGuardedUse_When_ARouteHandlerReturnsTheStep()
    {
        // arrange
        var run = CompileRoute("(Project project) => Rename(project, \"x\")");

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal("StepEndpointRouteBuilderExtensions", RouteOwner(run));
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM410", "Rename(project, \"x\")"), (issue.Id, Span(issue)));
        Assert.Equal(
            "'Rename(project, \"x\")' requires 'Projects.Writable' on input 'Project'. "
                + "Foam verifies this only in the Execute of a composition. "
                + "Call 'Rename' in a [Step] that establishes 'Projects.Writable' first, and run that step. "
                + "Do not remove the condition from 'Rename'."
                + DiagnosticMessages.Docs("FOAM410"),
            issue.GetMessage());
    }

    [Fact]
    public async Task Analyze_Should_ReportGuardedUse_When_ARouteHandlerIsTheGuardedFactory()
    {
        // arrange
        var run = CompileRoute("Projects.Steps.Rename", legacyFactories: true);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal("EndpointRouteBuilderExtensions", RouteOwner(run));
        Assert.Equal(["FOAM410", "FOAM605"], issues.Select(static issue => issue.Id));
        Assert.All(issues, static issue => Assert.Equal("Projects.Steps.Rename", Span(issue)));
    }

    [Fact]
    public async Task Analyze_Should_AcceptTheHandler_When_ItReturnsACompositionThatEstablishesTheCondition()
    {
        // arrange
        var run = CompileRoute(
            "(Project project) => new RenameChecked(project)",
            """
            public sealed record Denied;

            public static partial class S
            {
                [Step] public sealed partial record CheckWrite([Ensures<Writable>] Project Project)
                {
                    private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new Denied());

                    private static bool IsWritable([Proves<Writable>] Project project) => project.Id > 0;
                }
            }

            [Step] public sealed partial record RenameChecked(Project Project)
            {
                private IStep<Project> Execute() => CheckWrite(Project).Then(_ => Rename(Project, "x"));
            }
            """);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal("StepEndpointRouteBuilderExtensions", RouteOwner(run));
        Assert.Empty(issues);
    }

    private static string RouteOwner(RunResult run)
    {
        var token = TestContext.Current.CancellationToken;
        var tree = run.Output.SyntaxTrees.Single(tree => tree.FilePath == "Steps.cs");
        var mapping = tree.GetRoot(token)
            .DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Single(static call => call.Expression.ToString() == "app.MapPost");
        var method =
            Assert.IsType<IMethodSymbol>(
                run.Output.GetSemanticModel(tree).GetSymbolInfo(mapping, token).Symbol,
                exactMatch: false);
        return method.ContainingType.Name;
    }

    private static RunResult CompileRoute(string handler, string extra = "", bool legacyFactories = false)
    {
        var test = new CompilationTest(
            $$"""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;
            using Foam;
            using static Foam.Flow;
            using static Projects.{{(legacyFactories ? "Steps" : "SExtensions")}};
            namespace Projects;
            public static class Routes
            {
                public static void Map(IEndpointRouteBuilder app)
                    => app.MapPost("/rename", {{handler}});
            }
            {{extra}}
            """,
            withAspNetCore: true);
        test.Add(legacyFactories ? LegacySteps : s_groupedSteps, "Projects.cs");
        return test.Run();
    }

    [Theory]
    [InlineData("await e.ExecuteAsync(Rename(p, \"x\"));", "Rename(p, \"x\")")]
    [InlineData("await e.ExecuteAsync(new Projects.S.Rename(p, \"x\"));", "new Projects.S.Rename(p, \"x\")")]
    [InlineData("var step = Rename(p, \"x\"); await e.ExecuteAsync(step);", "step")]
    [InlineData("IStep<Project> step = Rename(p, \"x\"); await e.ExecuteAsync(step);", "Rename(p, \"x\")")]
    [InlineData("IStep<Project, Projects.S.Rename.Error> step = Rename(p, \"x\"); _ = step;", "Rename(p, \"x\")")]
    [InlineData("ITypedStep<Project, Projects.S.Rename.Result> step = Rename(p, \"x\"); _ = step;", "Rename(p, \"x\")")]
    [InlineData("IStep<Project> Work() => Rename(p, \"x\"); await e.ExecuteAsync(Work());", "Rename(p, \"x\")")]
    [InlineData("await RunAny(e, Rename(p, \"x\"));", "Rename(p, \"x\")")]
    [InlineData("await e.ExecuteAsync(RenameTwice(p));", "RenameTwice(p)")]
    [InlineData("await e.ExecuteAsync(Rename(p, \"x\").Map(q => q.Name));", "Rename(p, \"x\")")]
    [InlineData("await e.ExecuteAsync(Ok(\"x\").Then(n => Rename(p, n)));", "Rename(p, n)")]
    [InlineData("await e.ExecuteAsync(CanWrite(p).Then(_ => Rename(p, \"x\")));", "Rename(p, \"x\")")]
    [InlineData("await e.ExecuteAsync(Pass(Rename(p, \"x\")));", "Rename(p, \"x\")")]
    [InlineData("await e.ExecuteAsync(ForEach(new[] { p }, q => Rename(q, \"x\")));", "Rename(q, \"x\")")]
    [InlineData("await ((IStep<Project>)Rename(p, \"x\")).RunAsync(c);", "Rename(p, \"x\")")]
    [InlineData("await c.Runtime.ExecuteAsync(Rename(p, \"x\"), c);", "Rename(p, \"x\")")]
    [InlineData("await e.ExecuteAsync(Resolve(p));", "Resolve(p)")]
    [InlineData("Projects.S.Rename? optional = parameter; _ = optional?.RunAsync(c);", "optional")]
    [InlineData(
        "var step = Rename(p, \"x\").Assume<Writable>(); Change(ref step); await e.ExecuteAsync(step);",
        "step")]
    [InlineData(
        "var step = Rename(p, \"x\").Assume<Writable>(); void ChangeLater() { step = parameter; } "
            + "ChangeLater(); await e.ExecuteAsync(step);",
        "step")]
    [InlineData("Projects.S.Rename Work() => parameter.Assume<Writable>(); await e.ExecuteAsync(Work());", "Work()")]
    [InlineData(
        "await c.Runtime.ExecuteAsync(context: c, root: parameter, plan: Projects.S.Rename.Plan);",
        "parameter")]
    [InlineData("await e.ExecuteAsync(parameter);", "parameter")]
    [InlineData("Func<Project, string, Rename> make = Projects.Steps.Rename; _ = make;", "Projects.Steps.Rename")]
    [InlineData("await Rename(p, \"x\").RunAsync(c);", "Rename(p, \"x\")")]
    [InlineData("await c.Runtime.ExecuteAsync(Projects.S.Rename.Plan, Rename(p, \"x\"), c);", "Rename(p, \"x\")")]
    [InlineData("await c.Runtime.RunAsync(Projects.S.Rename.Plan, Rename(p, \"x\"), c);", "Rename(p, \"x\")")]
    [InlineData("await e.ExecuteAsync(Guard(Rename(p, \"x\"), p).Assume<Writable>());", "Rename(p, \"x\")")]
    [InlineData(
        "var step = Rename(p, \"x\").Assume<Writable>(); step = parameter; await e.ExecuteAsync(step);",
        "step")]
    [InlineData(
        "await e.ExecuteAsync(Rename(p, \"x\").Assume<Writable>() with { Name = \"y\" });",
        "Rename(p, \"x\").Assume<Writable>() with { Name = \"y\" }")]
    [InlineData(
        "await e.ExecuteAsync(p.Id == 0 ? parameter.Assume<Writable>() : parameter.Assume<Writable>());",
        "p.Id == 0 ? parameter.Assume<Writable>() : parameter.Assume<Writable>()")]
    [InlineData("await e.ExecuteAsync(Helpers.Assume<Writable>(parameter));", "Helpers.Assume<Writable>(parameter)")]
    public async Task Analyze_Should_ReportGuardedUse_When_TheStepBecomesRunnable(string body, string span)
    {
        // arrange
        var run = CreateCaller(body, reference: true, legacyFactories: span == "Projects.Steps.Rename").Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM410", DiagnosticSeverity.Error, span), (issue.Id, issue.Severity, Span(issue)));
        var step = span == "RenameTwice(p)" ? "RenameTwice" : "Rename";
        Assert.Equal(
            $"'{span}' requires 'Projects.Writable' on input 'Project'. "
                + "Foam verifies this only in the Execute of a composition. "
                + $"Call '{step}' in a [Step] that establishes 'Projects.Writable' first, and run that step. "
                + $"Do not remove the condition from '{step}'."
                + DiagnosticMessages.Docs("FOAM410"),
            issue.GetMessage());
    }

    [Theory]
    [InlineData("await e.ExecuteAsync(ReadAudited(\"x\"));", "ReadAudited(\"x\")")]
    [InlineData("await e.ExecuteAsync(default(Projects.S.ReadAudited));", "default(Projects.S.ReadAudited)")]
    public async Task Analyze_Should_NameTheScope_When_TheStepRequiresAScope(string body, string span)
    {
        // arrange
        var run = CreateCaller(body).Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM410", span), (issue.Id, Span(issue)));
        Assert.Equal(
            $"'{span}' requires the scope 'Projects.AuditScope'. Foam verifies this only in the Execute of a composition. "
                + "Call 'ReadAudited' inside that scope in a [Step], and run that step. "
                + "Do not remove the condition from 'ReadAudited'."
                + DiagnosticMessages.Docs("FOAM410"),
            issue.GetMessage());
    }

    [Theory]
    [InlineData("Rename(p, \"x\").Assume<Writable>()", "Projects.Active", "Rename", "Project", "Active", false)]
    [InlineData(
        "Rename(p, \"x\").Assume<Writable>().Assume<string>()",
        "Projects.Active",
        "Rename",
        "Project",
        "Active",
        false)]
    [InlineData("Rename(p, \"x\").Assume<Writable>()", "Projects.Active", "Rename", "Project", "Active", true)]
    [InlineData("Checked<int, Active>(1).Assume<Writable>()", "Projects.Active", "Checked", "Value", "Active", false)]
    [InlineData("ReadAudited(\"x\").Assume<Writable>()", "Projects.AuditScope", "ReadAudited", "", "AuditScope", false)]
    public async Task Analyze_Should_NameOnlyMissingRequirements_When_TheStepHasAnAssumption(
        string step,
        string condition,
        string name,
        string input,
        string shortName,
        bool directRun)
    {
        // arrange
        var body = directRun ? $"await {step}.RunAsync(c);" : $"await e.ExecuteAsync({step});";
        var run = CreateCaller(body, reference: true, secondCondition: true).Run();
        var requirement = input.Length == 0 ? "" : $" on input '{input}'";

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM410", step), (issue.Id, Span(issue)));
        Assert.Equal(
            $"'{step}' does not name '{condition}', which '{name}' requires{requirement}. "
                + $"If this test runs '{name}' on its own, add '.Assume<{shortName}>()'."
                + DiagnosticMessages.Docs("FOAM410"),
            issue.GetMessage());
        var identity = name == "Checked" ? "Projects.S.Checked<int, Projects.Active>" : "Projects.S." + name;
        Assert.Equal(
            (identity, input, condition, ""),
            (
                issue.Properties["foam.step"],
                issue.Properties["foam.input"],
                issue.Properties["foam.fact"],
                issue.Properties["foam.fix"]));
    }

    [Theory]
    [InlineData("await e.ExecuteAsync(new S.LocalLeaf(1));", "new S.LocalLeaf(1)")]
    [InlineData(
        "_ = Projects.S.Rename.Replace(async (step, context) => Projects.S.Rename.Result.From(await (step with { Name = \"y\" }).RunAsync(context)));",
        "step with { Name = \"y\" }")]
    [InlineData(
        "_ = Projects.S.Rename.Replace(async (step, context) => Projects.S.Rename.Result.From(await context.InvokeAsync(step with { Name = \"y\" })));",
        "step with { Name = \"y\" }")]
    [InlineData("Helpers.Replace((step, context) => context.InvokeAsync(step));", "step")]
    [InlineData(
        "_ = Projects.S.Rename.Replace(async (step, context) => { step = parameter; return Projects.S.Rename.Result.From(await context.InvokeAsync(step)); });",
        "step")]
    public async Task Analyze_Should_ReportGuardedUse_When_NoVerifiedReplacementReceivesTheStep(
        string body,
        string span)
    {
        // arrange
        var run = CreateCaller(body).Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM410", span), (issue.Id, Span(issue)));
    }

    [Fact]
    public async Task Analyze_Should_ListBothRequirements_When_TheStepNeedsAnInputConditionAndAScope()
    {
        // arrange
        var run = CreateCaller("await e.ExecuteAsync(AuditedWrite(p));", reference: true).Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM410", issue.Id);
        Assert.Equal(
            "'AuditedWrite(p)' requires the scope 'Projects.AuditScope', 'Projects.Writable' on input 'Project'. "
                + "Foam verifies this only in the Execute of a composition. "
                + "Call 'AuditedWrite' in a [Step] that establishes 'Projects.AuditScope', 'Projects.Writable' first, "
                + "and run that step. Do not remove the condition from 'AuditedWrite'."
                + DiagnosticMessages.Docs("FOAM410"),
            issue.GetMessage());
        Assert.Equal(
            ("Projects.S.AuditedWrite", "", "", ""),
            (
                issue.Properties["foam.step"],
                issue.Properties["foam.input"],
                issue.Properties["foam.fact"],
                issue.Properties["foam.fix"]));
    }

    [Fact]
    public async Task Analyze_Should_ReportGuardedUse_When_ALeafInvokesTheStep()
    {
        // arrange
        var run = Create(
                """
                [Step] public readonly partial record struct Read(Project Project)
                {
                    private async Task<Project> Execute(StepContext context)
                        => (await context.InvokeAsync(Rename(Project, "x"))).Value;
                }
                """)
            .Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM410", "Rename(Project, \"x\")"), (issue.Id, Span(issue)));
    }

    [Theory]
    [InlineData("private IStep<Project> Mine => {0}; private IStep<Project> Execute() => Mine;")]
    [InlineData("private static readonly IStep<Project> Mine = {0}; private IStep<Project> Execute() => Mine;")]
    [InlineData("private IStep<Project> Mine() => {0}; private IStep<Project> Execute() => Ok(P);")]
    [InlineData(
        "private static class Nested {{ internal static IStep<Project> Mine => {0}; }} "
            + "private IStep<Project> Execute() => Ok(P);")]
    public async Task Analyze_Should_IgnoreAssume_When_AMemberBelongsToAComposition(string format)
    {
        foreach (var suffix in new[] { "", ".Assume<Writable>()" })
        {
            // arrange
            var expression = "Rename(new Project(1, \"p\"), \"x\")" + suffix;
            var members = string.Format(System.Globalization.CultureInfo.InvariantCulture, format, expression);
            var run = Create(
                    $$"""
                    [Step] public sealed partial record Compose(Project P) { {{members}} }
                    """)
                .Run();

            // act
            var issues = await run.AnalyzeAsync();

            // assert
            run.AssertValid();
            var issue = Assert.Single(issues, issue => issue.Id == "FOAM410");
            Assert.Equal(expression, Span(issue));
            Assert.Equal(
                $"'{expression}' requires 'Projects.Writable' on input 'Project'. "
                    + "Foam verifies this only in the Execute of a composition. "
                    + "Call 'Rename' in a [Step] that establishes 'Projects.Writable' first, and run that step. "
                    + "Do not remove the condition from 'Rename'."
                    + DiagnosticMessages.Docs("FOAM410"),
                issue.GetMessage());
        }
    }

    [Fact]
    public async Task Analyze_Should_ExplainAssume_When_ItBindsInsideAValidComposition()
    {
        // arrange
        var run = Create(
                """
                [Step] public sealed partial record Compose(Project P)
                {
                    private IStep<Project> Execute() => Ok(Rename(P, "x").Assume<Writable>().Project);
                }
                """)
            .Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM206", issue.Id);
        Assert.Equal(
            "'Rename(P, \"x\").Assume<Writable>()' in 'global::Compose' assumes a condition inside of a composition. "
                + "'Assume' works only in a test, outside of a composition. Remove '.Assume<Writable>()'."
                + DiagnosticMessages.Docs("FOAM206"),
            issue.GetMessage());
    }

    [Theory]
    [InlineData("await e.ExecuteAsync(Rename(p, \"x\").Assume<Writable>().Assume<Active>());")]
    [InlineData("await e.ExecuteAsync(Rename(p, \"x\").Assume<Active>().Assume<Writable>());")]
    [InlineData("var step = Rename(p, \"x\").Assume<Writable>().Assume<Active>(); await e.ExecuteAsync(step);")]
    [InlineData("var step = Rename(p, \"x\"); await e.ExecuteAsync(step.Assume<Writable>().Assume<Active>());")]
    [InlineData("await e.ExecuteAsync(RenameTwice(p).Assume<Writable>().Assume<Active>());")]
    [InlineData("await e.ExecuteAsync(Move(p, p).Assume<Writable>());")]
    [InlineData("await e.ExecuteAsync(Secret(9).Assume<Writable>());")]
    [InlineData("var a = Rename(p, \"x\").Assume<Writable>(); var b = a.Assume<Active>(); await e.ExecuteAsync(b);")]
    [InlineData("await e.ExecuteAsync(Provide(ReadAudited(\"x\").Assume<AuditScope>(), new AuditScope()));")]
    [InlineData(
        "await e.ExecuteAsync(Echo(1).Assume<Writable>()); await e.ExecuteAsync(Echo(\"x\").Assume<Writable>());")]
    [InlineData("await e.ExecuteAsync(Checked<int, Active>(1).Assume<Active>());")]
    [InlineData(
        "await e.ExecuteAsync(Guard(Rename(p, \"x\").Assume<Writable>().Assume<Active>(), p).Assume<Writable>());")]
    [InlineData("await e.ExecuteAsync(Rename(p, \"x\").Assume<Writable>().Assume<Active>().Map(q => q.Name));")]
    [InlineData("await e.ExecuteAsync(new Projects.S.Rename(p, \"x\").Assume<Writable>().Assume<Active>());")]
    [InlineData(
        "await Task.WhenAll(new[] { \"x\" }.Select(async n => await e.ExecuteAsync(Rename(p, n).Assume<Writable>().Assume<Active>())));")]
    [InlineData("await e.ExecuteAsync(Echo<string?>(null).Assume<Writable>());")]
    [InlineData(
        "_ = Projects.S.Rename.Replace(async (step, context) => Projects.S.Rename.Result.From(await step.RunAsync(context)));")]
    [InlineData(
        "_ = Projects.S.Rename.Replace(async (step, context) => Projects.S.Rename.Result.From(await context.InvokeAsync(step)));")]
    [InlineData("var r = await e.ExecuteAsync(Echo((a: 1, b: 2)).Assume<Writable>()); _ = r.Value.b;")]
    [InlineData("ImmutableArray<IStep> expected = [CanWrite(p), Rename(p, \"x\")]; _ = expected;")]
    [InlineData("object notRunnable = Rename(p, \"x\"); _ = notRunnable;")]
    [InlineData("await e.ExecuteAsync(ReadScope());")]
    [InlineData("await Rename(p, \"x\").Assume<Writable>().Assume<Active>().RunAsync(c);")]
    [InlineData(
        "await c.Runtime.ExecuteAsync(Projects.S.Rename.Plan, Rename(p, \"x\").Assume<Writable>().Assume<Active>(), c);")]
    public async Task Analyze_Should_AcceptTheUse_When_TheStepIsNotRunnableOrNamesAllRequirements(string body)
    {
        // arrange
        var run = CreateCaller(body, reference: true, secondCondition: true).Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
    }

    [Theory]
    [InlineData(
        "_ = Projects.S.Rename.Replace(async (step, context) => Projects.S.Rename.Result.From(await step.RunAsync(context)));")]
    [InlineData(
        "_ = Projects.S.Rename.Replace(async (step, context) => Projects.S.Rename.Result.From(await context.InvokeAsync(step)));")]
    [InlineData("await e.ExecuteAsync(new S.LocalLeaf(1).Assume<Writable>());")]
    [InlineData("await e.ExecuteAsync(new S.LocalEcho<string>(\"x\").Assume<Writable>());")]
    [InlineData(
        "await e.ExecuteAsync(new S.LocalWrap<int>(new S.LocalLeaf(1).Assume<Writable>(), 2).Assume<Writable>());")]
    public async Task Analyze_Should_AcceptTheUse_When_TheStepIsReplacedOrAssumedLocally(string body)
    {
        // arrange
        var run = CreateCaller(body).Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
    }

    [Theory]
    [InlineData("Provide(ReadAudited(\"x\"), new AuditScope())", "string")]
    [InlineData("global::S.InAuditScope(ReadAudited(\"x\"))", "string")]
    [InlineData("CanWrite(P).Then(_ => Pass(Rename(P, \"x\")))", "Project")]
    [InlineData("ForEach(new[] { P }, q => CanWrite(q).Then(_ => Rename(q, \"x\")))", "ImmutableArray<Project>")]
    [InlineData(
        "ParallelForEach(new[] { P }, q => CanWrite(q).Then(_ => Rename(q, \"x\")))",
        "ImmutableArray<Project>")]
    [InlineData("CanWrite(P).Then(_ => Validate(Rename(P, \"x\"), Rename(P, \"y\")))", "(Project, Project)")]
    [InlineData("CanWrite(P).Then(_ => Rename(P, \"x\").OrElse(Rename(P, \"y\")))", "Project", "FOAM304")]
    [InlineData("CanWrite(P).Then(_ => Rename(P, \"x\").Retry(On<NameTaken>(Recurs(1))))", "Project")]
    [InlineData("CanWrite(P).Then(_ => Rename(P, \"x\").OrElse(_ => Rename(P, \"y\")))", "Project")]
    [InlineData(
        "from allowed in CanWrite(P) from pair in WhenAll(Rename(P, \"a\"), Rename(P, \"b\")) "
            + "from name in Rename(P, \"c\").Map(q => q.Name) "
            + "from next in name.Length > 0 ? Rename(P, \"d\") : Rename(P, \"e\") select next",
        "Project")]
    public async Task Analyze_Should_LeaveTheUseToPlanAnalysis_When_ACompositionCallsAGuardedStep(
        string plan,
        string result,
        string? warning = null)
    {
        // arrange
        var run = Create(
                $$"""
                public static partial class S
                {
                    [Step] public sealed partial record InAuditScope<T>(IStep<T> Next)
                    {
                        private IStep<T> Execute() => Provide(Next, new AuditScope());
                    }
                }
                [Step] public sealed partial record Compose(Project P)
                {
                    private IStep<{{result}}> Execute() => {{plan}};
                }
                """,
                reference: true)
            .Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity >= DiagnosticSeverity.Warning));
        Assert.Equal(warning is null ? [] : [warning], issues.Select(static issue => issue.Id));
    }

    [Fact]
    public async Task Analyze_Should_AcceptAssume_When_AMemberOfAnotherClassReturnsTheStep()
    {
        // arrange
        var run = Create(
                """
                public static class Holder
                {
                    public static IStep<Project> Mine => Rename(new Project(1, "p"), "x").Assume<Writable>();
                }
                [Step] public sealed partial record Compose
                {
                    private IStep<Project> Execute() => Holder.Mine;
                }
                """)
            .Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
    }

    public static TheoryData<string, string, bool> DirectForms
        => new()
        {
            { "var n = (Projects.S.Rename?){step}; IStep<Project>? bound = n; _ = bound;", "n", false },
            { "var n = (Projects.S.Rename?){step}; _ = (IStep<Project>)n!;", "n", false },
            { "var n = (Projects.S.Rename?){step}; _ = c.InvokeAsync<Project>(n!);", "n", false },
            { "var run = {step}.RunAsync; _ = run;", "{step}", false },
            { "Func<StepContext, ValueTask<Result<Project>>> run = {step}.RunAsync; _ = run;", "{step}", false },
            { "IStep<Project>[] bound = [.. new[] { {step} }]; _ = bound;", "{step}", false },
            { "ImmutableArray<IStep<Project>> bound = [.. new[] { {step} }]; _ = bound;", "{step}", false },
            {
                "System.Collections.Generic.HashSet<IStep<Project>> bound = [.. new[] { {step} }]; _ = bound;",
                "{step}",
                true
            },
            {
                "IStep<Project>[] bound = [.. new[] { 0 }.Select(_ => {step})]; _ = bound;",
                "new[] { 0 }.Select(_ => {step})",
                false
            },
            { "foreach (IStep<Project> bound in new[] { {step} }) { _ = bound; }", "{step}", false },
            { "var pair = ({step}, 1); (IStep<Project>, int) bound = pair; _ = bound;", "pair", false },
            { "var pair = ({step}, 1); (IStep<Project> bound, int n) = pair; _ = (bound, n);", "pair", false },
            { "var pair = (({step}, 1), 2); ((IStep<Project>, int), int) bound = pair; _ = bound;", "pair", false },
            { "if ({step} is IStep<Project> bound) { _ = bound; }", "{step}", false },
            { "if ({step} is IStep<Project> bound and not null) { _ = bound; }", "{step}", false },
            { "switch ({step}) { case IStep<Project> bound: _ = bound; break; }", "{step}", false },
            { "_ = {step} switch { IStep<Project> bound => bound };", "{step}", false },
            {
                "_ = c.CallAsync<Project, Projects.S.Rename>(call: 1, step: {step}, caller: typeof(Projects.S.Rename));",
                "{step}",
                false
            },
            { "var n = (Projects.S.Rename?){step}; IStep<Project>? bound = n; _ = bound;", "n", true },
            { "var run = {step}.RunAsync; _ = run;", "{step}", true },
            { "IStep<Project>[] bound = [.. new[] { {step} }]; _ = bound;", "{step}", true },
            { "foreach (IStep<Project> bound in new[] { {step} }) { _ = bound; }", "{step}", true },
            { "var pair = ({step}, 1); (IStep<Project>, int) bound = pair; _ = bound;", "pair", true },
            { "var pair = ({step}, 1); (IStep<Project> bound, int n) = pair; _ = (bound, n);", "pair", true },
            { "if ({step} is IStep<Project> bound) { _ = bound; }", "{step}", true },
            { "switch ({step}) { case IStep<Project> bound: _ = bound; break; }", "{step}", true },
            { "_ = {step} switch { IStep<Project> bound => bound };", "{step}", true },
            { "_ = c.CallAsync<Project, Projects.S.Rename>({step}, typeof(Projects.S.Rename), 1);", "{step}", true }
        };

    [Theory]
    [MemberData(nameof(DirectForms))]
    public async Task Analyze_Should_ReportTheBoundary_When_CSharpMakesTheStepRunnable(
        string form,
        string span,
        bool reference)
    {
        // arrange
        const string value = "parameter";
        var run = CreateCaller(form.Replace("{step}", value, StringComparison.Ordinal), reference).Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM410", issue.Id);
        Assert.Equal(span.Replace("{step}", value, StringComparison.Ordinal), Span(issue));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_AcceptTheBoundary_When_AllConditionsAreNamed(bool reference)
    {
        // arrange
        var run = CreateCaller(
                """
                Projects.S.Rename? optional = parameter;
                IStep<Project>? optionalBound = optional?.Assume<Writable>().Assume<Active>();
                Projects.S.RenameTwice? maybe = RenameTwice(p);
                optionalBound = maybe?.Assume<Writable>().Assume<Active>();
                var named = (parameter.Assume<Writable>().Assume<Active>())!;
                var run = named.RunAsync;
                IStep<Project>[] spread = [.. new[] { named }];
                foreach (IStep<Project> item in new[] { named }) { _ = item; }
                var pair = (named, 1);
                (IStep<Project>, int) tuple = pair;
                (IStep<Project> bound, int n) = pair;
                if (named is IStep<Project> matched) { _ = matched; }
                switch (named) { case IStep<Project> matchedAgain: _ = matchedAgain; break; }
                _ = named switch { IStep<Project> matchedLast => matchedLast };
                _ = c.CallAsync<Project, Projects.S.Rename>(named, typeof(Projects.S.Rename), 1);
                _ = (optionalBound, run, spread, tuple, bound, n);
                """,
                reference,
                secondCondition: true)
            .Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_AcceptANullConditionalAssume_When_ItIsTheOnlyCall(bool reference)
    {
        // arrange
        var run = CreateCaller(
                """
                Projects.S.Rename? optional = parameter;
                IStep<Project>? first = optional?.Assume<Writable>();
                Projects.S.RenameTwice? maybe = RenameTwice(p);
                IStep<Project> second = maybe?.Assume<Writable>()!;
                _ = (first, second);
                """,
                reference)
            .Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_ReportOnlyTheMissingCondition_When_AConditionalAssumeIsPartial(bool reference)
    {
        // arrange
        var run = CreateCaller(
                """
                Projects.S.Rename? optional = parameter;
                IStep<Project>? bound = optional?.Assume<Writable>();
                _ = bound;
                """,
                reference,
                secondCondition: true)
            .Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM410", issue.Id);
        Assert.Equal("optional?.Assume<Writable>()", Span(issue));
        Assert.Equal("Projects.Active", issue.Properties["foam.fact"]);
    }

    public static MatrixTheoryData<string, bool> ConditionalAssumeForms
        => new(
            [
                "_ = step?.ASSUME?.RunAsync(c);",
                "_ = step?.ASSUME?.Map(x => x.Name);",
                "IStep<Project>? bound = step?.ASSUME?.Assume<Writable>(); _ = bound;",
                "_ = step?.ASSUME?.Assume<Writable>()?.RunAsync(c);",
                "_ = (step?.ASSUME)?.RunAsync(c);",
                "await e.ExecuteAsync((step?.ASSUME)!);",
                "Projects.S.RenameTwice?[]? items = [step]; _ = items?[0]?.ASSUME?.RunAsync(c);"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(ConditionalAssumeForms))]
    public async Task Analyze_Should_NameOnlyMissingConditions_When_AConditionalAssumeIsChained(
        string form,
        bool reference)
    {
        // arrange
        var run = CreateCaller(
                "Projects.S.RenameTwice? step = RenameTwice(p); _ = step!.Assume<Writable>(); "
                    + form.Replace("ASSUME", "Assume<Writable>()", StringComparison.Ordinal),
                reference,
                secondCondition: true)
            .Run();
        run.AssertValid();

        // act
        var cancellationToken = TestContext.Current.CancellationToken;
        var issues = await Task.Run(run.AnalyzeAsync, cancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(60), cancellationToken);

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM410", issue.Id);
        Assert.Equal("Projects.Active", issue.Properties["foam.fact"]);
        Assert.Contains("does not name 'Projects.Active'", issue.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(ConditionalAssumeForms))]
    public async Task Analyze_Should_AcceptTheUse_When_AConditionalAssumeNamesEveryCondition(
        string form,
        bool reference)
    {
        // arrange
        var run = CreateCaller(
                "Projects.S.RenameTwice? step = RenameTwice(p); _ = step!.Assume<Writable>(); "
                    + form.Replace("ASSUME", "Assume<Writable>().Assume<Active>()", StringComparison.Ordinal),
                reference,
                secondCondition: true)
            .Run();
        run.AssertValid();

        // act
        var cancellationToken = TestContext.Current.CancellationToken;
        var issues = await Task.Run(run.AnalyzeAsync, cancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(60), cancellationToken);

        // assert
        Assert.Empty(issues);
    }

    public static MatrixTheoryData<string, bool> UnwrappedAssumeForms
        => new(
            [
                "Projects.S.Rename? named = parameter.Assume<Writable>().ASSUME; await e.ExecuteAsync(named.Value);",
                "Projects.S.RenameTwice? step = RenameTwice(p); _ = step!.Assume<Writable>(); "
                    + "await e.ExecuteAsync(step?.Assume<Writable>().ASSUME ?? throw new Exception());",
                "var tuple = (parameter.Assume<Writable>().ASSUME, 1); "
                    + "(IStep<Project>, int)? bound = tuple; _ = bound;"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(UnwrappedAssumeForms))]
    public async Task Analyze_Should_KeepAssumptions_When_TheValuePassesThroughNullable(string form, bool reference)
    {
        // arrange
        var run = CreateCaller(
                form.Replace("ASSUME", "Assume<Active>()", StringComparison.Ordinal),
                reference,
                secondCondition: true)
            .Run();
        run.AssertValid();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Empty(issues);
    }

    [Theory]
    [MemberData(nameof(UnwrappedAssumeForms))]
    public async Task Analyze_Should_ReportOnlyAnUnnamedCondition_When_TheValuePassesThroughNullable(
        string form,
        bool reference)
    {
        // arrange
        var run = CreateCaller(
                form.Replace("ASSUME", "Assume<Writable>()", StringComparison.Ordinal),
                reference,
                secondCondition: true)
            .Run();
        run.AssertValid();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM410", issue.Id);
        Assert.Equal("Projects.Active", issue.Properties["foam.fact"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_ReportTheStep_When_ARefExtensionReplacesAnAssumedLocal(bool reference)
    {
        // arrange
        var test = CreateCaller(
            """
            var step = parameter.Assume<Writable>();
            step.Change();
            await e.ExecuteAsync(step);
            """,
            reference);
        test.Add(
            """
            using Projects;
            public static class Mutations
            {
                public static void Change(this ref Projects.S.Rename step) => step = default;
            }
            """,
            "Mutations.cs");

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM410", issue.Id);
        Assert.Equal("step", Span(issue));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Analyze_Should_ReportAGuardedInputOnce_When_TheCodeCopiesItIntoThePlan(
        bool reference,
        bool directCall)
    {
        // arrange
        var call = directCall
            ? "_ = default(StepContext).CallAsync<Project, Projects.S.Rename>(step, typeof(Compose), 1);"
            : "";
        var run = Create(
                $$"""
                [Step] public sealed partial record Compose(Project P, Projects.S.Rename Input)
                {
                    private IStep<Project> Execute() => CanWrite(P).Then(_ => Ok(P)).Map(project =>
                    {
                        var step = Input;
                        Projects.S.Rename? maybe = step;
                        IStep<Project>? optional = maybe;
                        var execute = step.RunAsync;
                        IStep<Project>[] spread = [.. new[] { step }];
                        foreach (IStep<Project> item in new[] { step }) { _ = item; }
                        var pair = (step, 1);
                        (IStep<Project>, int) tuple = pair;
                        (IStep<Project> bound, int count) = pair;
                        if (step is IStep<Project> test) { _ = test; }
                        switch (step) { case IStep<Project> label: _ = label; break; }
                        _ = step switch { IStep<Project> arm => arm };
                        {{call}}
                        _ = (optional, execute, spread, tuple, bound, count);
                        return project;
                    });
                }
                """,
                reference)
            .Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal(directCall ? ["FOAM205", "FOAM207"] : ["FOAM205"], issues.Select(static issue => issue.Id));
        Assert.Equal("Input", Span(issues[0]));
        Assert.Contains(
            run.Result.GeneratedSources,
            static source =>
                source.HintName.StartsWith("Foam.PlanNodes.", StringComparison.Ordinal)
                && source.SourceText.ToString().Contains("foreach (", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Analyze_Should_AcceptTheBoundaries_When_TheStepsAreUnguarded()
    {
        // arrange
        var run = CreateCaller(
                """
                var step = CanWrite(p);
                Projects.S.CanWrite? maybe = step;
                IStep<Unit>? optional = maybe;
                var execute = step.RunAsync;
                IStep<Unit>[] spread = [.. new[] { step }];
                foreach (IStep<Unit> item in new[] { step }) { _ = item; }
                var pair = (step, 1);
                (IStep<Unit>, int) tuple = pair;
                (IStep<Unit> bound, int count) = pair;
                if (step is IStep<Unit> test) { _ = test; }
                switch (step) { case IStep<Unit> label: _ = label; break; }
                _ = step switch { IStep<Unit> arm => arm };
                _ = c.CallAsync<Unit, Projects.S.CanWrite>(step, typeof(Calls), 1);
                _ = (optional, execute, spread, tuple, bound, count);
                """,
                reference: true)
            .Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_ReportTheBoundary_When_AReplacementDoesNotRunTheOriginalInPlace(bool reference)
    {
        // arrange
        var run = CreateCaller(
                """
                _ = Projects.S.Rename.Replace(async (step, context) =>
                {
                    Projects.S.Rename? maybe = step;
                    IStep<Project>? optional = maybe;
                    var execute = step.RunAsync;
                    IStep<Project>[] spread = [.. new[] { step }];
                    foreach (IStep<Project> item in new[] { step }) { _ = item; }
                    var pair = (step, 1);
                    (IStep<Project>, int) tuple = pair;
                    (IStep<Project> bound, int count) = pair;
                    if (step is IStep<Project> test) { _ = test; }
                    switch (step) { case IStep<Project> label: _ = label; break; }
                    _ = step switch { IStep<Project> arm => arm };
                    _ = context.CallAsync<Project, Projects.S.Rename>(step, typeof(Calls), 1);
                    _ = (optional, execute, spread, tuple, bound, count);
                    return Projects.S.Rename.Result.From(await step.RunAsync(context));
                });
                """,
                reference)
            .Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal(10, issues.Length);
        Assert.All(issues, issue => Assert.Equal("FOAM410", issue.Id));
    }

    [Fact]
    public async Task Analyze_Should_AcceptInspection_When_ATypeTestDoesNotBindAVariable()
    {
        // arrange
        var run = CreateCaller(
                """
                _ = parameter is IStep<Project>;
                _ = parameter is IStep<Project> _;
                switch (parameter) { case IStep<Project>: break; }
                _ = parameter switch { IStep<Project> => 1 };
                System.Collections.Generic.IEnumerable<IStep<Project>> steps = new[] { RenameTwice(p) };
                Func<Projects.S.RenameTwice> factory = () => RenameTwice(p);
                Func<IStep<Project>> build = factory;
                _ = (steps, build);
                """,
                reference: true)
            .Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Empty(issues);
    }

    private static string Span(Diagnostic issue)
        => issue
            .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(issue.Location.SourceSpan);

    private static CompilationTest CreateCaller(
        string body,
        bool reference = false,
        bool secondCondition = false,
        bool legacyFactories = false)
        => Create(
            $$"""
            public static partial class S
            {
                [Step] public readonly partial record struct LocalLeaf([Requires<Writable>] int Value)
                {
                    private int Execute() => Value;
                }
                [Step] public readonly partial record struct LocalEcho<T>([Requires<Writable>] T Value)
                {
                    private T Execute() => Value;
                }
                [Step] public sealed partial record LocalWrap<T>(IStep<T> Next, [Requires<Writable>] int Id)
                {
                    private IStep<T> Execute() => Next;
                }
            }
            public static class Helpers
            {
                public static Projects.S.Rename Assume<TCondition>(Projects.S.Rename step) => step;
                public static void Replace(Func<Projects.S.Rename, StepContext, ValueTask<Result<Project>>> replacement) { }
            }
            public static class Calls
            {
                private static Projects.S.Rename Resolve(Project p) => Rename(p, "x");
                private static void Change(ref Projects.S.Rename step) => step = default;
                private static Task RunAny<T>(IStepExecutor e, IStep<T> step) => e.ExecuteAsync(step).AsTask();
                public static async Task Run(IStepExecutor e, Project p, StepContext c, Projects.S.Rename parameter)
                {
                    await Task.CompletedTask;
                    {{body}}
                }
            }
            """,
            reference,
            secondCondition,
            legacyFactories);

    private static CompilationTest Create(
        string source,
        bool reference = false,
        bool secondCondition = false,
        bool legacyFactories = false)
    {
        var imports = legacyFactories
            ? Imports.Replace("Projects.SExtensions", "Projects.Steps", StringComparison.Ordinal)
            : Imports;
        if (legacyFactories)
        {
            source = source.Replace("Projects.S.Rename", "Rename", StringComparison.Ordinal);
        }

        var declarations = legacyFactories ? LegacySteps : s_groupedSteps;
        var steps = secondCondition
            ? declarations
                .Replace(
                    "Rename([Requires<Writable>]",
                    "Rename([Requires<Writable>, Requires<Active>]",
                    StringComparison.Ordinal)
                .Replace(
                    "RenameTwice([Requires<Writable>]",
                    "RenameTwice([Requires<Writable>, Requires<Active>]",
                    StringComparison.Ordinal)
                .Replace(
                    "AuditedWrite([Requires<Writable>]",
                    "AuditedWrite([Requires<Writable>, Requires<Active>]",
                    StringComparison.Ordinal)
            : declarations;
        if (reference)
        {
            var library = new CompilationTest(steps, "Library").Run().EmitReference();
            return new CompilationTest(
                imports + "\n" + source,
                "Consumer",
                library,
                withTesting: true,
                withResilience: true);
        }

        var test = new CompilationTest(imports + "\n" + source, withTesting: true, withResilience: true);
        test.Add(steps, "Projects.cs");
        return test;
    }
}
