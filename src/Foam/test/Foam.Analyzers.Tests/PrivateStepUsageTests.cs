namespace Foam.Analyzers.Tests;

public sealed class PrivateStepUsageTests
{
    private const string Header = """
        using System;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        using static Shop.Steps;
        namespace Shop;
        public sealed record Missing;
        public sealed class Store { public int Value => 1; }
        [Step] public sealed partial record Pass<T>(IStep<T> Next)
        {
            private IStep<T> Execute() => Next;
        }
        [Step] public sealed partial record RunsAll(IStep<int>[] Steps) { private int Execute() => Steps.Length; }
        [Step] public sealed partial record RunsFunc(Func<IStep<int>> Give) { private int Execute() => 1; }
        public sealed record Work(IStep<int> Step, string Name);
        [Step] public sealed partial record RunsWork(Work Work) { private int Execute() => 1; }

        """;

    [Theory]
    [InlineData("Create()", "public IStep<int> Create() => Step(() => 1);", "is public")]
    [InlineData("Create<int>()", "private IStep<int> Create<T>() => Step(() => 1);", "has type parameters")]
    [InlineData(
        "Create()",
        "private IStep<int> Create() => Step(() => 1); private int Create(int i) => i;",
        "another member named 'Create'")]
    [InlineData(
        "Create(Ok(1))",
        "private IStep<int> Create(IStep<int> child) => Step(() => 1);",
        "takes the step 'child'")]
    [InlineData(
        "Create(Input)",
        "private IStep<int> Create(in int value) => Step(() => 1);",
        "takes 'value' by reference")]
    [InlineData(
        "Create()",
        "private IStep<int> Create() => Step(GetValue); private static int GetValue() => 1;",
        "instead of a lambda")]
    [InlineData(
        "Create()",
        "private IStep<int> Create() => Step<Store, int>(store => store.Value);",
        "does not name the type of 'store'")]
    [InlineData("Create()", "private IStep<int> Create() => Step(() => 1)!;", "not the whole body")]
    [InlineData("Create()", "private IStep<int> Create() => (IStep<int>)Step(() => 1);", "not the whole body")]
    [InlineData("Create()", "private IStep<int> Create() => Step((Func<int>)(() => 1));", "instead of a lambda")]
    [InlineData(
        "Create()",
        "private partial IStep<int> Create(); private partial IStep<int> Create() => Step(() => 1);",
        "not the whole body")]
    [InlineData("RunAsync()", "private IStep<int> RunAsync() => Step(() => 1);", "another member named 'RunAsync'")]
    public async Task Analyze_Should_ReportOneUseError_When_ThePrivateDeclarationHasTheWrongShape(
        string body,
        string declaration,
        string expected)
    {
        // arrange
        var test = Create(body, declaration);

        // act
        var diagnostics = await test.Run(allowAuthoredErrors: true).AnalyzeAsync();

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM231", issue.Id);
        Assert.Contains(expected, issue.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Step(() => 1)", "")]
    [InlineData("Value", "private IStep<int> Value => Step(() => 1);")]
    [InlineData("Ok(1)", "private int Value() { Step(() => 1); return 1; }")]
    [InlineData("Ok(1)", "private int Value() { void Local() { Step(() => 1); } Local(); return 1; }")]
    [InlineData("Ok(1)", "private int Value() { Action action = () => Step(() => 1); action(); return 1; }")]
    public async Task Analyze_Should_RequireAPrivateMethodBody_When_FlowStepAppearsElsewhere(string body, string extra)
    {
        // arrange
        var test = Create(body, extra);

        // act
        var diagnostics = await test.Run(allowAuthoredErrors: true).AnalyzeAsync();

        // assert
        Assert.Equal("FOAM231", Assert.Single(diagnostics).Id);
    }

    [Fact]
    public async Task Analyze_Should_RejectFlowStep_When_AStaticImportWinsOverAnApplicationMethod()
    {
        // arrange
        var test = new CompilationTest(
            """
            using System;
            using static Foam.Flow;
            using static Tools;
            public static class Tools { public static void Step(Func<object> body) { } }
            public static class Caller { public static void Call() { Step(() => "a"); } }
            """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM231", Assert.Single(diagnostics).Id);
    }

    [Theory]
    [InlineData("RunsAll([Create(), Create()])", 2)]
    [InlineData("RunsFunc(() => Create())", 1)]
    [InlineData("RunsFunc(Create)", 1)]
    [InlineData("RunsWork(new Work(Create(), \"a\"))", 1)]
    public async Task Analyze_Should_RejectPrivateCalls_When_TheyAreValuesRatherThanPlanNodes(string body, int count)
    {
        // arrange
        var test = Create(body, "private IStep<int> Create() => Step(() => 1);");

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(Enumerable.Repeat("FOAM231", count), diagnostics.Select(d => d.Id));
        Assert.All(diagnostics, issue => Assert.Contains("is passed on as a value here", issue.GetMessage()));
    }

    [Theory]
    [InlineData("RunsFunc((Func<IStep<int>>)Create)", "")]
    [InlineData("TakeDelegate(Create)", "")]
    [InlineData("Keep((object)Create)", "")]
    [InlineData("from n in Ok(1) let f = (Func<IStep<int>>)Create from r in RunsFunc(f) select r", "")]
    [InlineData(
        "Other()",
        "private IStep<int> Other() => Step(() => { var f = (Func<IStep<int>>)Create; return 1; });")]
    [InlineData("Keep(this?.Create())", "")]
    public async Task Analyze_Should_RejectPrivateReferences_When_TheyArePassedAsData(string body, string extra)
    {
        // arrange
        var test = Create(body, "private IStep<int> Create() => Step(() => 1); " + extra);
        test.Add(
            """
            using System;
            using Foam;
            namespace Shop;
            [Step] public sealed partial record TakeDelegate(Delegate Value) { private int Execute() => 1; }
            [Step] public sealed partial record Keep(object? Value) { private int Execute() => 1; }
            """,
            "Consumers.cs");

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM231", Assert.Single(diagnostics).Id);
    }

    [Theory]
    [InlineData("Create().Map(x => x.Typo)")]
    [InlineData("Pass(Create(), \"five\")")]
    [InlineData("Create().Then(x => Typo(x))")]
    public async Task Analyze_Should_NotReportPrivateUsage_When_AnEnclosingCallDoesNotBind(string body)
    {
        // arrange
        var test = Create(body, "private IStep<int> Create() => Step(() => 1);");

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Contains(run.Output.GetDiagnostics(TestContext.Current.CancellationToken), d => d.Id.StartsWith("CS"));
        Assert.DoesNotContain(diagnostics, d => d.Id == "FOAM231");
    }

    [Theory]
    [InlineData("(Store s) => s.Typo()")]
    [InlineData("(Store s) => { return s.Typo(); }")]
    public async Task Analyze_Should_LeaveOnlyTheCompilerError_When_AValidPrivateDeclarationHasATypo(string lambda)
    {
        // arrange
        var test = Create("Create()", $"private IStep<int> Create() => Step({lambda});");

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(diagnostics);
        var errors = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        Assert.Equal("CS1061", Assert.Single(errors).Id);
    }

    [Theory]
    [InlineData("Value", "private IStep<int> Value => Create();")]
    [InlineData("Other()", "private IStep<int> Other() => Step(() => { _ = Create(); return 1; });")]
    public async Task Analyze_Should_RejectPrivateCalls_When_TheyOccurOutsideExecute(string body, string extra)
    {
        // arrange
        var test = Create(body, "private IStep<int> Create() => Step(() => 1); " + extra);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM231", issue.Id);
        Assert.Contains("Call it in 'Execute'", issue.GetMessage());
    }

    [Theory]
    [InlineData("Pass(Create())")]
    [InlineData("Ok(1).Then(Create)")]
    [InlineData("ForEach(new[] { 1 }, i => Create(i)).Map(values => values[0])")]
    [InlineData("WhenAll(Create(), Create()).Map((a, b) => a + b)")]
    [InlineData("Input > 0 ? Create() : Create(1)")]
    [InlineData("Input switch { > 0 => Create(), _ => Create(1) }")]
    public async Task Analyze_Should_AllowPrivateCalls_When_TheyArePlanNodes(string body)
    {
        // arrange
        var test = Create(body, "private IStep<int> Create(int value = 0) => Step(() => value);");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Theory]
    [InlineData("Ok(1).Map(_ => Create()).Map(_ => 1)")]
    [InlineData("from i in Ok(1) let pending = Create() select i")]
    public async Task Analyze_Should_KeepProjectionErrors_When_AProjectionConstructsAPrivateStep(string body)
    {
        // arrange
        var test = Create(body, "private IStep<int> Create() => Step(() => 1);");

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM205", Assert.Single(issues).Id);
    }

    [Theory]
    [InlineData("Step(() => Check())", "int", "FOAM301")]
    [InlineData("Step<int>(() => default(Result<int>))", "int", "FOAM301")]
    [InlineData("Step(async void () => { await Task.Yield(); })", "Unit", "FOAM103")]
    [InlineData("Step(Task () => Task.FromResult(Input < 0 ? Error(new Missing()) : Ok()))", "Unit", "FOAM301")]
    [InlineData("Step(void () => Error(new Missing()))", "Unit", "FOAM301")]
    [InlineData("Step(object () => Input < 0 ? Error(new Missing()) : Ok(1))", "object", "FOAM301")]
    [InlineData("Step<object>(() => Task.FromResult(Input < 0 ? Error(new Missing()) : Ok(1)))", "object", "FOAM301")]
    [InlineData(
        "Step<Store>((Store s) => Task.FromResult(Input < 0 ? Error(new Missing()) : Ok(s.Value)))",
        "Unit",
        "FOAM301")]
    public async Task Analyze_Should_RejectUnreadableOutcomes_When_ThePrivateDelegateCanLoseAnError(
        string expression,
        string value,
        string expected)
    {
        // arrange
        var test = Create(
            "Create()",
            $"private IStep<{value}> Create() => {expression}; private static Result<int> Check() => Error(new Missing());",
            value);

        // act
        var diagnostics = await test.Run(allowAuthoredErrors: true).AnalyzeAsync();

        // assert
        Assert.Equal(expected, Assert.Single(diagnostics).Id);
    }

    [Theory]
    [InlineData("Ok(1)", "[Requires<Store>] private int GetValue() => 1;")]
    [InlineData("Read()", "private IStep<int> Read() => Step([Requires<Store>] () => 1);")]
    [InlineData("Read()", "private IStep<int> Read() => Step(([Requires<Store>] Store store) => store.Value);")]
    public async Task Analyze_Should_ReportTheAttribute_When_TheScopeIsNotOnThePrivateMethod(string body, string member)
    {
        // arrange
        var test = Create(body, member);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM405", Assert.Single(diagnostics).Id);
    }

    [Theory]
    [InlineData(
        "Create()",
        "int",
        "private IStep<int> Create() => Step(Result<int> () => Error<object>(new Missing()));",
        "FOAM302")]
    [InlineData(
        "Create().Map(value => value.Length)",
        "int",
        "private IStep<string> Create() => Step(Result<string> () => Error(\"bad\"));",
        "FOAM311")]
    [InlineData(
        "Create().Map(value => value?.Length ?? 0)",
        "int",
        "private IStep<string?> Create() => Step(Result<string?> () => Error(\"bad\"));",
        "FOAM311")]
    [InlineData(
        "Create().Map(value => value ?? 0)",
        "int",
        "private IStep<int?> Create() => Step(Result<int?> () => Error(1));",
        "FOAM311")]
    [InlineData(
        "Create()",
        "IStep<int>",
        "private IStep<IStep<int>> Create() => Step(Result<IStep<int>> () => Ok<IStep<int>>(Ok(1)));",
        "FOAM205")]
    public async Task Analyze_Should_IdentifyThePrivateLeaf_When_ALeafOutcomeViolatesItsContract(
        string body,
        string value,
        string declaration,
        string expected)
    {
        // arrange
        var test = Create(body, declaration, value);

        // act
        var issues = await test.Run(allowAuthoredErrors: true).AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal(expected, issue.Id);
        Assert.Contains("Shop.Run.Create", issue.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Analyze_Should_AllowOrdinaryCodeInTheLambda_When_OnlyItsOwnReturnIsAnOutcome()
    {
        // arrange
        var test = Create(
            "Create()",
            """
            private IStep<int> Create() => Step(async () =>
            {
                var name = nameof(Create);
                Func<Result<int>> unrelated = () => Check();
                try
                {
                    await Task.Yield();
                    _ = unrelated();
                    return Ok(name.Length);
                }
                finally
                {
                    GC.KeepAlive(name);
                }
            });
            private static Result<int> Check() => Error(new Missing());
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    private static CompilationTest Create(string body, string members, string value = "int")
        => new(
            Header
                + $$"""
                [Step] public sealed partial record Run(int Input)
                {
                    private IStep<{{value}}> Execute() => {{body}};
                    {{members}}
                }
                """,
            withImplementationOutput: true);
}
