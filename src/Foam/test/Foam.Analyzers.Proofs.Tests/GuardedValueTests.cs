using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class GuardedValueTests
{
    private const string ProjectModel = """
        using Foam;
        namespace Projects;
        public sealed record Project(int Id);
        public sealed class Writable;
        public sealed class Audit;
        public sealed record Missing;
        """;

    private const string Records = """
        [Step] public sealed partial record Load(Project Value) { private Project Execute() => Value; }
        [Step] public sealed partial record Touch([Requires<Writable>] Project Project)
        {
            private Project Execute() => Project;
        }
        [Step, Requires<Audit>] public sealed partial record Audited(Project Project)
        {
            private Project Execute() => Project;
        }
        [Step] public sealed partial record Named<T>([Requires(nameof(T))] Project Project)
        {
            private Project Execute() => Project;
        }
        [Step] public sealed partial record Open(Project Project) { private Project Execute() => Project; }
        [Step] public sealed partial record OpenStream { private System.IO.MemoryStream Execute() => new(); }
        [Step] public sealed partial record Finish([Requires<Writable>] Project Project)
        {
            private void Execute() { }
        }
        [Step] public sealed partial record Find([Requires<Writable>] Project Project)
        {
            private Project? Execute() => Project.Id > 0 ? Project : null;
        }
        [Step] public sealed partial record Check([Ensures<Writable>] Project Project)
        {
            private static bool IsWritable([Proves<Writable>] Project project) => true;

            private IStep<Unit> Execute() => IsWritable(Project) ? Flow.Ok() : Flow.Error("unchecked");
        }
        [Step] public sealed partial record Pass<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
        [Step] public sealed partial record Accept(object Value, Project Project) { private Project Execute() => Project; }
        [Step] public sealed partial record AcceptFunc(System.Func<Project, Touch> Value, Project Project)
        {
            private Project Execute() => Project;
        }
        [Step] public sealed partial record AcceptDelegate(System.Delegate Value, Project Project)
        {
            private Project Execute() => Project;
        }
        [Step] public sealed partial record AcceptGeneric<T>(T Value, Project Project)
        {
            private Project Execute() => Project;
        }
        [Step] public sealed partial record Fail
        {
            private Result<Project> Execute() => Flow.Error(new Missing());
        }
        [Step] public sealed partial record Hold<T>(T Value) { private T Execute() => Value; }
        [Step] public sealed partial record Many(System.Collections.Generic.IReadOnlyList<IStep<Project>> Work)
        {
            private async System.Threading.Tasks.ValueTask<Project> Execute(StepContext context)
                => (await context.InvokeAsync(Work[0])).Value;
        }
        """;

    private const string Library = ProjectModel + "\npublic static partial class S {\n" + Records + "\n}";

    // Qualified method groups select the nested type on the grouped facade.
    private const string LegacyLibrary = ProjectModel + "\n" + Records;

    private static readonly Lazy<MetadataReference> s_reference = new(() =>
        new CompilationTest(Library, "Projects").Run().EmitReference()
    );

    private static readonly Lazy<MetadataReference> s_legacyReference = new(() =>
        new CompilationTest(LegacyLibrary, "Projects").Run().EmitReference()
    );

    private static readonly (string Value, string Creation)[] s_containers =
    [
        ("new IStep<Project>[] { Touch(P) }", "Touch(P)"),
        ("((IStep<Project>[])[Touch(P)])", "Touch(P)"),
        ("((IStep<Project>)Touch(P), 1)", "Touch(P)"),
        ("new Box(Touch(P))", "Touch(P)"),
        ("((Func<Project, IStep<Project>>)(p => Touch(p)))", "Touch(p)"),
        ("((Func<Project, IStep<Project>>)Touch)", "Touch")
    ];

    public static MatrixTheoryData<string, bool> ValuePlaces
        => new(
            [
                "from p in Load(P) let x = VALUE select Ignore(x, p)",
                "Load(P).Map(p => VALUE).Map(_ => P)",
                "from p in Load(P) select Ignore(VALUE, p)",
                "Ok(VALUE).Map(_ => P)",
                "Provide(Load(P), VALUE)",
                "Fail().OrElse(_ => Ok(Ignore(VALUE, P)))",
                "WhenAll(Ok(VALUE), Load(P)).Map((_, p) => p)",
                "Validate(Load(P), Ok(VALUE)).Map((p, _) => p)",
                "ForEach(new[] { VALUE }, _ => Ok(P)).Map(items => items[0])",
                "ParallelForEach(new[] { VALUE }, _ => Ok(P)).Map(items => items[0])",
                "VALUE is var x && Use(x) ? Load(P) : Input",
                "P.Id switch { 1 when Use(VALUE) => Load(P), _ => Input }",
                "Accept(VALUE, P)",
                "AcceptGeneric(VALUE, P)",
                "new Projects.S.Accept(VALUE, P)",
                "Table[VALUE]"
            ],
            [false, true]);

    public static IEnumerable<TheoryDataRow<string, string, bool>> OtherCreations()
    {
        (string Body, string Creation)[] rows =
        [
            ("Ok(new IStep<Project>[] { new Projects.S.Touch(P) }).Map(_ => P)", "new Projects.S.Touch(P)"),
            ("Ok(new Projects.S.Touch[] { new(P) }).Map(_ => P)", "new(P)"),
            ("Ok(new Projects.S.Touch?[] { default(Projects.S.Touch) }).Map(_ => P)", "default(Projects.S.Touch)"),
            ("Ok(new Projects.S.Touch?[] { default }).Map(_ => P)", "default"),
            ("Ok(new[] { Template with { Project = P } }).Map(_ => P)", "Template with { Project = P }"),
            ("Accept((object)Touch(P), P)", "Touch(P)"),
            ("AcceptGeneric(Touch(P), P)", "Touch(P)"),
            ("Accept((object)(P.Id > 0 ? Touch(P) : Input), P)", "Touch(P)"),
            ("Ok(new[] { Pass(Touch(P)) }).Map(_ => P)", "Touch(P)"),
            ("Ok(new[] { Audited(P) }).Map(_ => P)", "Audited(P)"),
            ("Ok(new[] { Named<Writable>(P) }).Map(_ => P)", "Named<Writable>(P)"),
            ("Ok<object>(Touch(P)).Map(_ => P)", "Touch(P)"),
            ("Ok<IStep<Project>>(Touch(P)).Map(_ => P)", "Touch(P)"),
            ("from p in Ok(P) let work = new IStep<Project>[] { Touch(p) } from r in work[0] select r", "Touch(p)"),
            ("Ok(P).Map(p => new IStep<Project>[] { Touch(p) }).Then(work => work[0])", "Touch(p)"),
            ("ForEach(new IStep<Project>[] { Touch(P) }, s => s).Map(items => items[0])", "Touch(P)"),
            ("ParallelForEach(new IStep<Project>[] { Touch(P) }, s => s).Map(items => items[0])", "Touch(P)"),
            ("from p in Load(P) from r in new Forwarded(Ok(p).Then(Touch)) select r", "Touch"),
            ("from p in Load(P) from r in new IStep<Project>[] { Ok(p).Then(Touch) }[0] select r", "Touch"),
            ("from p in Load(P) from r in new Box(Ok(p).Then<Project, Project>(Touch)).Child select r", "Touch"),
            ("from p in Load(P) from r in new Box(Ok(p).Do(Touch)).Child select r", "Touch"),
            ("new Box(Touch(P)) is { } b ? b.Child : Input", "Touch(P)"),
            ("new IStep<Project>[] { Touch(P) } is [var s] ? s : Input", "Touch(P)"),
            ("P.Id switch { 1 when new Box(Touch(P)) is { } b => b.Child, _ => Input }", "Touch(P)"),
            ("(Stored.Slot = Touch(P)) is null ? Input : Stored.Slot!", "Touch(P)"),
            ("(Stored.Slot = Touch(P)) switch { _ => Stored.Slot! }", "Touch(P)"),
            ("Table[Touch, P]", "Touch"),
            ("Table[Projects.Steps.Touch, P]", "Projects.Steps.Touch"),
            ("Array.ConvertAll<Project, IStep<Project>>([P], Touch)[0]", "Touch"),
            ("new[] { P }.Select<Project, IStep<Project>>(Touch).ToArray()[0]", "Touch"),
            ("((IStep<Project>[])[.. new[] { P }.Select<Project, IStep<Project>>(Touch)])[0]", "Touch")
        ];
        foreach (var (body, creation) in rows)
        {
            yield return new(body, creation, false);
            yield return new(body, creation, true);
        }
    }

    public static MatrixTheoryData<string, bool> ComposedPlaces
        => new(
            [
                "from p in Load(P) where Check(p) from r in Touch(p) select r",
                "Load(P).Do(Check).Then(Touch)",
                "Check(P).Then(_ => Pass(Touch(P)))",
                "Check(P).Then(_ => new Projects.S.Pass<Project>(Touch(P)))",
                "Check(P).Then(_ => P.Id > 0 ? Touch(P) : Input)",
                "Check(P).Then(_ => P.Id switch { 1 => Touch(P), _ => Input })",
                "Check(P).Then(_ => WhenAll(Touch(P), Load(P)).Map((p, _) => p))",
                "Check(P).Then(_ => Validate(Touch(P), Load(P)).Map((p, _) => p))",
                "Check(P).Then(_ => Fail().OrElse(_ => Touch(P)))",
                "ForEach(new[] { P }, p => Check(p).Then(_ => Touch(p))).Map(items => items[0])",
                "ParallelForEach(new[] { P }, p => Check(p).Then(_ => Touch(p))).Map(items => items[0])",
                "Provide(Audited(P), new Audit())",
                "Check(P).Then(_ => Using(body: _ => Touch(P), acquire: OpenStream()))",
                "Check(P).Then(_ => Ok(P).Finally(cleanup: Finish(P)))",
                "Check(P).Then(_ => When(condition: P.Id > 0, Finish(P))).Map(_ => P)",
                "Check(P).Then(_ => When(action: Finish(P), condition: P.Id > 0)).Map(_ => P)",
                "Check(P).Then(_ => Pass(child: Touch(P)))",
                "Check(P).Then(_ => Touch(P)!.Pass())",
                "Check(P).Then(_ => Touch(P).Retry(new RetryOn<Missing>(Schedule.Recurs(2))))",
                "Check(P).Then(_ => Touch(P).Timeout(TimeSpan.FromSeconds(1)))",
                "Check(P).Then(_ => Touch(P)).Then(p => Ok<Project?>(p).IfNull(() => Error(new Missing())))",
                "Check(P).Then(_ => Find(P).IfNull(() => Error(new Missing())))",
                "Ok<Project?>(P).IfNull(() => Error(new Missing())).Do(Check).Then(Touch)",
                "Accept(nameof(Projects.S.Touch), P)",
                "Input",
                "Stored.Field",
                "Stored.Items[0]",
                "Stored.Property"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(ValuePlaces))]
    public async Task Analyze_Should_ReportGuardedCreations_When_AValueContainsThem(string plan, bool referenced)
    {
        // arrange
        var bodies = s_containers.Select(container => plan.Replace("VALUE", container.Value, StringComparison.Ordinal));
        var run = Compile(bodies, referenced);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal(s_containers.Select(container => container.Creation), GuardedSites(issues));
    }

    [Theory]
    [MemberData(nameof(ValuePlaces))]
    public async Task Analyze_Should_NotReportGuardedCreation_When_TheStepIsUnguarded(string plan, bool referenced)
    {
        // arrange
        var bodies = s_containers.Select(container =>
            plan.Replace(
                "VALUE",
                container.Value.Replace("Touch", "Open", StringComparison.Ordinal),
                StringComparison.Ordinal)
        );
        var run = Compile(bodies, referenced);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Empty(GuardedSites(issues));
    }

    [Theory]
    [MemberData(nameof(OtherCreations))]
    public async Task Analyze_Should_ReportAtTheCreation_When_ItIsNotAPlainCall(
        string body,
        string creation,
        bool referenced)
    {
        // arrange
        var run = Compile([body], referenced, legacyFactories: creation == "Projects.Steps.Touch");

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues, issue => issue.Id == "FOAM205");
        Assert.Equal(creation, Span(issue));
        var condition = body.Contains("Audited", StringComparison.Ordinal) ? "Projects.Audit" : "Projects.Writable";
        Assert.Equal(
            $"'{creation}' creates an unexecuted step in 'App.Compose0'. The step requires '{condition}'. "
                + "Foam cannot check a step's conditions inside a value. "
                + "Run the step with 'from' or 'Then' and pass on its returned value instead."
                + DiagnosticMessages.Docs("FOAM205"),
            issue.GetMessage());
    }

    [Theory]
    [MemberData(nameof(ComposedPlaces))]
    public async Task Analyze_Should_NotReportGuardedCreation_When_TheStepIsComposed(string body, bool referenced)
    {
        // arrange
        var run = Compile([body], referenced);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static issue => issue.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(issues, static issue => issue.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("Touch(P).Assume<Writable>()", "FOAM206")]
    [InlineData("Executor.ExecuteAsync(Touch(P))", "FOAM207")]
    [InlineData("Touch(P).RunAsync(default)", "FOAM207")]
    public async Task Analyze_Should_KeepTheExistingErrorForOnlyTheCreationItCovers(string first, string error)
    {
        foreach (var referenced in new[] { false, true })
        {
            // arrange
            var run = Compile([$"Ok(new object[] {{ {first}, Touch(new Project(2)) }}).Map(_ => P)"], referenced);

            // act
            var issues = await run.AnalyzeAsync();

            // assert
            Assert.Equal([error, "FOAM205"], issues.Select(issue => issue.Id));
            Assert.Equal("Touch(new Project(2))", Assert.Single(GuardedSites(issues)));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Analyze_Should_ReportCreations_When_AStepIsUsedAsAValue(bool referenced, bool mixed)
    {
        // arrange
        string[] shapes =
        [
            "from p in SOURCE from r in new Box(CREATE) is { } h ? h.Child : Input select r",
            "SOURCE.Then(p => Ok(new[] { CREATE }).Then(a => a[0]))",
            "SOURCE.Then(p => Ok(new Box(CREATE)).Then(a => a.Child))",
            "SOURCE.Then(p => WhenAll(Ok(new[] { CREATE }), Ok(1)).Then((a, _) => a[0]))",
            "SOURCE.Then(p => WhenAll(Ok(new Box(CREATE)), Ok(1)).Then((a, _) => a.Child))",
            "SOURCE.Then(p => ForEach(new[] { CREATE }, s => s).Map(a => a[0]))",
            "SOURCE.Then(p => Many([CREATE]))",
            "SOURCE.Then(p => Hold(CREATE).Then(s => s))",
            "from p in SOURCE let a = new[] { CREATE } from r in a[0] select r",
            "from p in SOURCE let a = (CREATE, 1) from r in a.Item1 select r",
            "from p in SOURCE let a = new Box(CREATE) from r in a.Child select r",
            "SOURCE.Map(p => new[] { CREATE }).Then(a => a[0])"
        ];
        string[] creations = ["Touch(p)", "((IStep<Project>)Touch(p))"];
        var source = mixed ? "App.S.OwnLoad(P)" : "Load(P)";
        var bodies =
            from shape in shapes
            from creation in creations
            select shape
                .Replace("SOURCE", source, StringComparison.Ordinal)
                .Replace("CREATE", creation, StringComparison.Ordinal);
        var run = Compile(bodies, referenced);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal(Enumerable.Repeat("Touch(p)", shapes.Length * creations.Length), GuardedSites(issues));
    }

    public static MatrixTheoryData<(string Body, string Creation), bool> MethodGroupsInValues
        => new(
            [
                ("AcceptDelegate(Touch, P)", "Touch"),
                ("Accept(Projects.Steps.Touch, P)", "Projects.Steps.Touch"),
                ("Ok<Delegate>(Touch).Map(_ => P)", "Touch"),
                ("Ok(new Delegate[] { Touch }).Map(_ => P)", "Touch")
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(MethodGroupsInValues))]
    public async Task Analyze_Should_ReportGuardedMethodGroups_When_TheTargetIsDelegateOrObject(
        (string Body, string Creation) row,
        bool referenced)
    {
        var run = Compile([row.Body], referenced, legacyFactories: row.Creation == "Projects.Steps.Touch");

        AssertNoCompilerErrors(run);
        Assert.Equal([row.Creation], GuardedSites(await run.AnalyzeAsync()));
    }

    public static MatrixTheoryData<(string Result, string Expected), bool> MapErrorResults
        => new(
            [
                ("(Delegate)Touch", "FOAM205"),
                ("Touch(P) as object", "FOAM205"),
                ("(object?)null ?? Touch(P)", "FOAM205"),
                ("(object)Touch(P)", "FOAM307"),
                ("P.Id > 0 ? (object)Touch(P) : error", "FOAM307"),
                ("P.Id switch { 1 => (object)Touch(P), _ => error }", "FOAM307")
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(MapErrorResults))]
    public async Task Analyze_Should_PreferFoam307_When_MapErrorReturnsAStep(
        (string Result, string Expected) row,
        bool referenced)
    {
        var run = Compile([$"Fail().MapError(error => {row.Result})"], referenced);

        AssertNoCompilerErrors(run);
        var error = Assert.Single(await run.AnalyzeAsync(), static issue => issue.Id is "FOAM205" or "FOAM307");
        Assert.Equal(row.Expected, error.Id);
        Assert.Equal(row.Result == "(Delegate)Touch" ? "Touch" : "Touch(P)", Span(error));
    }

    public static MatrixTheoryData<string, bool> IncompletePlans
        => new(
            [
                "Load(P).Do(Check).Then(p => Touch(p)).Map(p => p.MissingMember)",
                "Load(P).Do(Check).Then(p => P.Id > 0 ? Touch(p) : Ok(0))",
                "Load(P).Do(Check).Then(p => Touch(p).)"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(IncompletePlans))]
    public async Task Analyze_Should_NotReportGuardedCreation_When_TheCompositionHasACompilerError(
        string body,
        bool referenced)
    {
        var run = Compile([body], referenced);

        Assert.Contains(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static issue => issue is { Severity: DiagnosticSeverity.Error, Location.SourceTree.FilePath: "Steps.cs" });
        Assert.Empty(GuardedSites(await run.AnalyzeAsync()));
    }

    public static MatrixTheoryData<string, bool> ImperativeBodies
        => new(
            [
                "{ if (P.Id > 0) { return Touch(P); } return Input; }",
                "{ switch (P.Id) { case 1: return Touch(P); default: return Input; } }",
                "{ try { return Touch(P); } finally { } }"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(ImperativeBodies))]
    public async Task Analyze_Should_OnlyReportTheUnsupportedBody_When_AStatementReturnsAStep(
        string body,
        bool referenced)
    {
        var run = Compile([body], referenced);

        AssertNoCompilerErrors(run);
        Assert.Equal("FOAM211", Assert.Single(await run.AnalyzeAsync()).Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_ReportGuardedCreation_When_IfNullCreatesItInTheErrorPayload(bool referenced)
    {
        var run = Compile(["Ok<Project?>(P).IfNull(() => Error(new Box(Touch(P))))"], referenced);

        AssertNoCompilerErrors(run);
        Assert.Equal(["Touch(P)"], GuardedSites(await run.AnalyzeAsync()));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Analyze_Should_ReportHelpersReturningGuardedSteps_When_UsedInsideAValue(
        bool referenced,
        bool mixed)
    {
        var start = mixed ? "App.S.OwnLoad(P)" : "Load(P)";
        var rows =
            from helper in new[] { "Make", "Helpers.Make" }
            from row in new (string Body, string Id)[]
            {
                ("AcceptFunc(HELPER, p)", "FOAM205"),
                ("AcceptDelegate(HELPER, p)", "FOAM205"),
                ("Accept(HELPER, p)", "FOAM205"),
                ("AcceptFunc(value => HELPER(value), p)", "FOAM206"),
                ("AcceptDelegate((Project value) => HELPER(value), p)", "FOAM206"),
                ("Accept(HELPER(p), p)", "FOAM206"),
                ("Accept((Project value) => HELPER(value), p)", "FOAM206")
            }
            select (
                Body: $"{start}.Then(p => {row.Body.Replace("HELPER", helper, StringComparison.Ordinal)})",
                row.Id,
                helper);
        var examples = rows.ToArray();
        var run = Compile(examples.Select(static row => row.Body), referenced);

        AssertNoCompilerErrors(run);
        var issues = (await run.AnalyzeAsync()).Where(static issue => issue.Severity == DiagnosticSeverity.Error);
        Assert.Equal(
            examples.Select(static row => (row.Id, row.helper)),
            issues.Select(static issue => (issue.Id, Span(issue))));
    }

    [Theory]
    [InlineData("Accept(nameof(Make), P)")]
    [InlineData("Accept(nameof(Helpers.Make), P)")]
    [InlineData("Check(P).Then(_ => Touch(P))")]
    [InlineData("Accept(OpenFor, P)")]
    [InlineData("Accept(MakeObject(P), P)")]
    [InlineData("Accept(Helpers.MakeStep, P)")]
    [InlineData("Accept(Helpers.MakeStep(P), P)", "FOAM206")]
    [InlineData("Accept(((Func<Project, Projects.S.Touch>)Make)(P), P)", "FOAM206")]
    public async Task Analyze_Should_KeepExistingBehavior_When_AHelperOrValueIsNotAGuardedCreation(
        string body,
        string? existingError = null)
    {
        foreach (var referenced in new[] { false, true })
        {
            var run = Compile([body], referenced);

            AssertNoCompilerErrors(run);
            var issues = (await run.AnalyzeAsync())
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error)
                .Select(static issue => issue.Id);
            Assert.Equal(existingError is null ? [] : [existingError], issues);
        }
    }

    [Theory]
    [InlineData("Template")]
    [InlineData("GuardedInput")]
    public async Task Analyze_Should_ReportTheRead_When_AStoredGuardedStepIsPassedAsData(string value)
    {
        foreach (var referenced in new[] { false, true })
        {
            var run = Compile([$"Accept({value}, P)"], referenced);

            AssertNoCompilerErrors(run);
            var issue = Assert.Single(await run.AnalyzeAsync());
            Assert.Equal("FOAM205", issue.Id);
            Assert.Equal(value, Span(issue));
        }
    }

    private static void AssertNoCompilerErrors(RunResult run)
        => Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static issue => issue.Severity == DiagnosticSeverity.Error);

    private static IEnumerable<string> GuardedSites(IEnumerable<Diagnostic> issues)
        => issues
            .Where(issue =>
                issue.Id == "FOAM205" && issue.GetMessage().Contains("Foam cannot check", StringComparison.Ordinal)
            )
            .Select(Span);

    private static string Span(Diagnostic issue)
        => issue
            .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(issue.Location.SourceSpan);

    private static RunResult Compile(IEnumerable<string> bodies, bool referenced, bool legacyFactories = false)
    {
        var touchType = legacyFactories ? "Touch" : "Projects.S.Touch";
        var callers = string.Join(
            "\n",
            bodies.Select(
                (body, i) =>
                    $$"""
                    [Step] public sealed partial record Compose{{i}}(Project P, IStepExecutor Executor{{(
                        body == "Input" ? ", IStep<Project> Input" : "")}}{{(
                        body.Contains("GuardedInput", StringComparison.Ordinal) ? $", {touchType} GuardedInput" : "")}})
                    {
                        private static readonly {{touchType}} Template = new(new Project(0));
                        private static readonly StepTable Table = new();
                        {{(body == "Input" ? "" : "private IStep<Project> Input => Stored.Field;")}}
                        private IStep<Project> Execute() {{(body.StartsWith('{') ? body : $"=> {body};")}}
                        private static {{touchType}} Make(Project project) => new(project);
                        private static object MakeObject(Project project) => new {{touchType}}(project);
                        private static IStep<Project> OpenFor(Project project)
                            => Ok<Project?>(project).IfNull(() => Error(new Missing()));
                        private static bool Use<T>(T value) => true;
                        private static Project Ignore<T>(T value, Project project) => project;
                    }
                    """));
        var test = new CompilationTest(
            $$"""
            using System;
            using System.Linq;
            using Foam;
            using Foam.Resilience;
            using Foam.Testing;
            using Projects;
            using static Foam.Flow;
            using static Projects.{{(legacyFactories ? "Steps" : "SExtensions")}};
            namespace App;
            public static partial class S
            {
                [Step] public sealed partial record OwnLoad(Project Value) { private Project Execute() => Value; }
            }
            public sealed record Box(IStep<Project> Child);
            public sealed record Forwarded(IStep<Project> Next) : IStep<Project>
            {
                public IPlan<Project> Plan => Next.Plan;
            }
            public sealed class StepTable
            {
                public IStep<Project> this[object value] => Stored.Field;
                public IStep<Project> this[Func<Project, IStep<Project>> make, Project p] => make(p);
            }
            public static class Helpers
            {
                public static {{touchType}} Make(Project project) => new(project);
                public static IStep<Project> MakeStep(Project project) => (IStep<Project>)(object)new {{touchType}}(project);
            }
            public static class Stored
            {
                public static IStep<Project>? Slot;
                public static readonly IStep<Project> Field = Ok(new Project(0));
                public static readonly IStep<Project>[] Items = [Field];
                public static IStep<Project> Property => Field;
            }
            {{callers}}
            """,
            "Consumer",
            reference: referenced ? (legacyFactories ? s_legacyReference : s_reference).Value : null,
            withTesting: true,
            withResilience: true);
        if (!referenced)
        {
            test.Add(legacyFactories ? LegacyLibrary : Library, "Projects.cs");
        }

        return test.Run(allowAuthoredErrors: true);
    }
}
