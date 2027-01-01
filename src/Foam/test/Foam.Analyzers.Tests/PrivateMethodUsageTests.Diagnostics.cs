using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class PrivateMethodUsageTests
{
    [Theory]
    [InlineData(
        "private Read Make(int n) => new Read(n);",
        "Shop.Read",
        "Change the return type of 'Make' to 'IStep<T>', or compose a '[Step]' record directly.")]
    [InlineData(
        "private static Func<int, IStep<int>> Make = n => Ok(n);",
        "Foam.IStep<int>",
        "Make it a private method of this record, or a '[Step]' record.")]
    public async Task Analyze_Should_NameTheAuthoredHelperAndFix_When_AHelperCannotBeComposed(
        string members,
        string returned,
        string advice)
    {
        // arrange
        var test = Create(members, "=> new Read(Id).Then(n => Make(n));");

        // act
        var issues = await Analyze(test);

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM212", "Execute", "Make(n)"), (issue.Id, issue.Member, issue.Text));
        Assert.Equal(
            "'Shop.Run' composes the result of helper 'Make'. "
                + $"'Make(n)' returns '{returned}', not a declared plan call. "
                + advice
                + " "
                + Help("FOAM212"),
            issue.Message);
    }

    [Theory]
    [InlineData(
        "new Read(Id).Map(n => new StepExecutor().ExecuteAsync<int>(Find(n), default).GetHashCode())",
        "FOAM207")]
    [InlineData("new Lookup(Id).MapError(e => e switch { Missing => Find(Id) })", "FOAM307")]
    [InlineData("new Read(Id).Map(n => new { Value = Find(n) })", "FOAM222")]
    [InlineData("new Read(Id).Select(n => Find(n))", "FOAM201")]
    [InlineData("new Read(Id).Where(n => Check(n))", "FOAM201")]
    [InlineData("new Read(Id).Where(n => Find(n))", "FOAM201")]
    public async Task Analyze_Should_KeepTheOperationError_When_AnOperationRejectsAPrivateResultCall(
        string expression,
        string expected)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""
                [Step] public sealed partial record Lookup(int Id)
                {
                    private Result<int> Execute() => Id < 0 ? Error(new Missing()) : Ok(Id);
                }
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<object> Execute() => {{expression}}.Map(_ => (object)Id);
                    private Result<int> Find(int n) => Ok(n);
                    private Result<Unit> Check(int n) => Ok();
                }
                """,
            withImplementationOutput: true);

        // act
        var issues = await Analyze(test, allowAuthoredErrors: true);

        // assert
        Assert.Equal(expected, Assert.Single(issues).Id);
    }

    [Theory]
    [InlineData("First()", "private IStep<T> First() => Next(); private IStep<T> Next() => Child;")]
    [InlineData("Next(Child)", "private IStep<T> Next(IStep<T> work) => work;")]
    [InlineData("(this with { }).Next()", "private IStep<T> Next() => Ok(default(T)!);")]
    [InlineData("Next(1)", "private IStep<T> Next(in int id) => Ok(default(T)!);")]
    public async Task Analyze_Should_KeepThePrivateCallError_When_AWrapperPlanIsRejected(string call, string members)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""
                [Step] public sealed partial record Wrap<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => {{call}};
                    {{members}}
                }
                """,
            withImplementationOutput: true);

        // act
        var issues = await Analyze(test);

        // assert
        Assert.Equal("FOAM231", Assert.Single(issues).Id);
    }

    [Fact]
    public async Task Analyze_Should_ReportOneReceiverError_When_ARejectedCallIsBehindAForeignExtension()
    {
        // arrange
        var test = Create("private IStep<int> Load(int n) => new Read(n);", "=> (this with { }).Load(1).Mapp(n => n);");
        test.Add(
            """
            using System;
            using Foam;
            namespace Shop;
            public static class Extensions
            {
                public static IStep<int> Mapp(this IStep<int> step, Func<int, int> selector) => step;
                public static IStep<int> Mapp(this Run step, Func<int, int> selector) => Flow.Ok(1);
            }
            """,
            "Extensions.cs");

        // act
        var issues = await Analyze(test);

        // assert
        Assert.Equal(["FOAM212", "FOAM231"], issues.Select(static issue => issue.Id));
    }

    [Theory]
    [InlineData("ForEach<int, int>(new[] { 1 }, Find).Map(_ => Id)", "FOAM201", true)]
    [InlineData("ParallelForEach<int, int>(new[] { 1 }, Find, 2).Map(_ => Id)", "FOAM201", true)]
    [InlineData("Using<int, int>(new Read(Id), Find, _ => Ok())", "FOAM510", true)]
    [InlineData("new Read(Id).Map(Find).Map(_ => Id)", "FOAM201", false)]
    public async Task Analyze_Should_ExplainHowToRunTheResult_When_APlanPassesAResultMethodGroup(
        string body,
        string id,
        bool allowAuthoredErrors)
    {
        // arrange
        var test = Create("private Result<int> Find(int n) => Ok(n);", $"=> {body};");

        // act
        var issues = await Analyze(test, allowAuthoredErrors);

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal((id, "Find"), (issue.Id, issue.Text));
        var advice = allowAuthoredErrors
            ? "Pass a lambda that calls the method."
            : "Use 'Then' with a lambda that calls the method, then map its returned value.";
        Assert.Equal(
            "'Shop.Run' passes the private result method 'Find' as a method group. " + advice + " " + Help(id),
            issue.Message);
    }

    [Theory]
    [InlineData("Ok<object>(new Write(Id))", "", "Execute")]
    [InlineData("Find()", "private Result<object> Find() => Ok<object>(new Write(Id));", "Find")]
    public async Task Analyze_Should_NameTheCondition_When_ALeafReturnsAGuardedStep(
        string body,
        string members,
        string member)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""
                [Step] public sealed partial record Run(int Id)
                {
                    private Result<object> Execute() => {{body}};
                    {{members}}
                }
                """,
            withImplementationOutput: true);

        // act
        var issues = await Analyze(test);

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM205", member, "new Write(Id)"), (issue.Id, issue.Member, issue.Text));
        Assert.Equal(
            "'new Write(Id)' creates an unexecuted step in 'Shop.Run'. The step requires 'Shop.Checked'. "
                + "Foam cannot check a step's conditions inside a value. "
                + "Run the step with 'from' or 'Then' and pass on its returned value instead. "
                + Help("FOAM205"),
            issue.Message);
    }

    [Theory]
    [InlineData("Load(1) ?? Load(2)")]
    [InlineData("new Read(1) ?? Load(1)")]
    [InlineData("this?.Load(1).Map(n => n)")]
    public async Task Analyze_Should_KeepTheNullOperatorError_When_APlanCallIsNestedInsideIt(string expression)
    {
        // arrange
        var test = Create("private IStep<int> Load(int n) => Ok(n);", $"=> {expression};");

        // act
        var issues = await Analyze(test);

        // assert
        Assert.Equal("FOAM201", Assert.Single(issues).Id);
    }

    [Fact]
    public async Task Analyze_Should_KeepTheProjectionError_When_MapCallsAForeignStepHelper()
    {
        // arrange
        var test = Create("", "=> new Read(Id).Map(n => Helpers.Load1(n)).Map(_ => Id);");
        test.Add(
            """
            using Foam;
            namespace Shop;
            public static class Helpers
            {
                public static IStep<int> Load1(int n) => Flow.Ok(n);
            }
            """,
            "Helpers.cs");

        // act
        var issues = await Analyze(test);

        // assert
        Assert.Equal("FOAM205", Assert.Single(issues).Id);
    }

    [Theory]
    [InlineData("Load(Id)", "public string Name => nameof(Load);", "FOAM231")]
    [InlineData("Load(Id)", "private IStep<int> Load(string value) => new Write(value.Length);", "FOAM231")]
    [InlineData("Forward(Id)", "private IStep<int> Forward(int n) => Load(n);", "FOAM231")]
    [InlineData(
        "Load(Id)",
        "private IStep<int> Load(string value) => new Write(value.Length); public IStep<int> Outside() => Load(\"\");",
        "FOAM231,FOAM410")]
    public async Task Analyze_Should_KeepTheRelevantGuardErrors_When_ADeclarationIsRejected(
        string call,
        string member,
        string expected)
    {
        // arrange
        var test = Create("private IStep<int> Load(in int n) => new Write(n); " + member, $"=> {call};");

        // act
        var issues = await Analyze(test);

        // assert
        Assert.Equal(expected.Split(','), issues.Select(static issue => issue.Id));
    }

    [Fact]
    public async Task Analyze_Should_KeepTheRecordError_When_APlanOwnerIsNotPartial()
    {
        // arrange
        var test = new CompilationTest(
            Header
                + """
                [Step] public sealed record Run(int Id)
                {
                    private IStep<int> Execute() => Load(Id);
                    private IStep<int> Load(int n) => new Write(n);
                }
                """,
            withImplementationOutput: true);

        // act
        var issues = await Analyze(test);

        // assert
        Assert.Equal("FOAM101", Assert.Single(issues).Id);
    }

    [Theory]
    [InlineData("missing", true)]
    [InlineData("Plan", false)]
    [InlineData("Settings.Value", false)]
    public async Task Analyze_Should_ReportAnArgumentError_When_ANonGenericResultCallCannotBind(
        string value,
        bool compilerError)
    {
        // arrange
        var test = Create("private static Result<int> Find(object value) => Ok(1);", $"=> Find({value});");
        test.AddGenerator(new SettingsGenerator());

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issue = Assert.Single(await run.AnalyzeAsync());
        var errors = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static issue => issue.Severity == DiagnosticSeverity.Error)
            .Select(static issue => issue.Id);

        // assert
        Assert.Equal(compilerError ? ["CS0103"] : [], errors);
        var token = TestContext.Current.CancellationToken;
        var text = issue.Location.SourceTree!.GetText(token).ToString(issue.Location.SourceSpan);
        Assert.Equal(("FOAM231", $"Find({value})"), (issue.Id, text));
        Assert.Contains("Correct the arguments", issue.GetMessage());
        Assert.DoesNotContain("type arguments", issue.GetMessage());
    }

    [Fact]
    public async Task Analyze_Should_ReportTheAssumptionError_When_MapReturnsAnAssumedStep()
    {
        // arrange
        var test = new CompilationTest(
            "using Foam.Testing;\n"
                + Header
                + """
                public static class Outside
                {
                    public static object Setup() => new Write(1).Assume<Checked>();
                }
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<object> Execute()
                        => new Read(Id).Map<int, object>(n => new Write(n).Assume<Checked>());
                }
                """,
            withTesting: true,
            withImplementationOutput: true);

        // act
        var issues = await Analyze(test);

        // assert
        Assert.Equal(["FOAM205", "FOAM206"], issues.Select(static issue => issue.Id));
        Assert.Contains("Assume", issues[1].Message);
    }

    private sealed class SettingsGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
            => context.RegisterSourceOutput(
                context.CompilationProvider,
                static (output, _) =>
                    output.AddSource(
                        "Settings.g.cs",
                        "namespace Shop; internal static class Settings { public const int Value = 1; }"));
    }
}
