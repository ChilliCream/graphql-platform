using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class ResultUseTests
{
    private const string Source = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        using static SExtensions;

        public sealed record Project(int Id);
        public sealed record Pair(S.Load Value, int Other);

        public static partial class S
        {
            [Step] public sealed partial record Load(int Id) { private Project Execute() => new(Id); }
            [Step] public readonly partial record struct Fast(int Id) { private Project Execute() => new(Id); }
            [Step] public sealed partial record Touch(int Id) { private void Execute() { } }
        }

        public sealed class Add
        {
            public static S.Load operator +(Result<Project> result, Add other) => Load(1);
        }
        """;

    [Theory]
    [InlineData("static object Run() => Load(1) ?? Ok(new Project(2));")]
    [InlineData("static object Run(S.Fast? value) => value ?? Ok(new Project(2));")]
    [InlineData("static Result<Project>? Run(S.Fast? value) => value;")]
    [InlineData("static object Run() { Result<Project>? r = null; r ??= Load(1); return r; }")]
    [InlineData("static object Run() { Result<Project> r = Ok(new Project(1)); r += new Add(); return r; }")]
    [InlineData("static object Run() { var r = Load(1); r += new Add(); return r; }")]
    [InlineData("static object? Run((S.Load, int)? value) { (Result<Project>, int)? result = value; return result; }")]
    [InlineData("static object? Run((S.Load, int)? value) => ((Result<Project>, int)?)value;")]
    [InlineData("static object? Run(((S.Load, int), int)? value) => (((Result<Project>, int), int)?)value;")]
    [InlineData(
        "static object Run() { (Result<Project>, int)[] values = [.. new[] { (Load(1), 2) }]; return values; }")]
    [InlineData(
        """
            static object Run((S.Load, int)?[] source)
            {
                ReadOnlySpan<(Result<Project>, int)?> values = [.. source];
                return values.Length;
            }
            """)]
    [InlineData(
        """
            static object Run((S.Load, int)[] values)
            {
                foreach ((Result<Project>, int) value in values) { return value; }
                return 0;
            }
            """)]
    [InlineData(
        """
            static object Run((S.Load, int)[] values)
            {
                foreach ((Result<Project> value, int other) in values) { return value; }
                return 0;
            }
            """)]
    [InlineData(
        """
            static object Run(Pair[] values)
            {
                foreach ((Result<Project> value, int other) in values) { return value; }
                return 0;
            }
            """)]
    [InlineData(
        """
            static async Task<object> Run(IAsyncEnumerable<(S.Load, int)> values)
            {
                await foreach ((Result<Project>, int) value in values) { return value; }
                return 0;
            }
            """)]
    [InlineData(
        """
            static async Task<object> Run(IAsyncEnumerable<Pair> values)
            {
                await foreach ((Result<Project> value, int other) in values) { return value; }
                return 0;
            }
            """)]
    [InlineData("static object Run() { (Result<Project> value, int other) = new Pair(Load(1), 2); return value; }")]
    [InlineData(
        """
            static object Run()
            {
                (int tag, (Result<Project> value, int other)) = (0, new Pair(Load(1), 2));
                return value;
            }
            """)]
    public async Task Analyze_Should_ReportUnexecutedStep_When_AConversionIsStoredOnAnOuterOperation(string member)
    {
        // arrange
        var run = Compile($"internal static class Outside {{ {member} }}");

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error));
        Assert.Equal("FOAM205", Assert.Single(issues).Id);
    }

    [Fact]
    public async Task Analyze_Should_ReportBothOperands_When_BothCoalescesConvertAStep()
    {
        // arrange
        var run = Compile(
            """
            internal static class Outside
            {
                public static object Run(S.Load? first, S.Load? second) => first ?? second ?? Ok(new Project(2));
            }
            """);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal(["FOAM205", "FOAM205"], issues.Select(static issue => issue.Id));
        Assert.Equal(
            ["first", "second"],
            issues.Select(issue =>
                issue
                    .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                    .ToString(issue.Location.SourceSpan)
            ));
    }

    [Theory]
    [InlineData("private int Execute() { var r = Load(1) ?? Ok(new Project(1)); return r.Value.Id; }")]
    [InlineData("private IStep<Project> Execute() => Load(Id).Map(p => (Load(1) ?? Ok(p)).Value);")]
    [InlineData("private IStep<Project> Execute() => from p in Load(Id) select (Load(1) ?? Ok(p)).Value;")]
    [InlineData("private IStep<Project> Execute() => Load(Id).Do(p => When((Load(1) ?? Ok(p)).IsOk, Touch(1)));")]
    [InlineData("private IStep<Project> Execute() => Load((Load(1) ?? Ok(new Project(1))).Value.Id);")]
    public async Task Analyze_Should_ReportUnexecutedStep_When_CoalesceConvertsAStepInData(string execute)
    {
        // arrange
        var run = Compile($"[Step] public sealed partial record Case(int Id) {{ {execute} }}");

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues, static issue => issue.Id == "FOAM205");
        var text = issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken);
        Assert.Equal("Load(1)", text.ToString(issue.Location.SourceSpan));
    }

    [Theory]
    [InlineData("Load(Id).Map(p => Id > 0 ? Ok(Load(1)) : Ok(p)).Map(r => r.Value)", "Map")]
    [InlineData("from p in Load(Id) let r = Ok(Load(1)) select p", "let")]
    [InlineData("Provide(Load(Id), Ok(Load(1)))", "Provide")]
    public async Task Analyze_Should_ReportOnlyTheProjection_When_ResultUseIsAlsoAProjection(string body, string kind)
    {
        // arrange
        var run = Compile(
            $"[Step] public sealed partial record Case(int Id) {{ private IStep<Project> Execute() => {body}; }}");

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues, static issue => issue.Id == "FOAM205");
        Assert.Contains($"'{kind}' treats", issue.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public static IStep<Project> Pick(int id) => id > 0 ? Load(1) : Ok(new Project(2));")]
    [InlineData("public static object Pick(int id) => id > 0 ? Load(1) : Ok(new Project(2));")]
    [InlineData("public static object Pick(int id) { var r = id > 0 ? Load(1) : Ok(new Project(2)); return r; }")]
    [InlineData("public static object Pick(int id) => id switch { 0 => Load(1), _ => Ok(new Project(2)) };")]
    public async Task Analyze_Should_NameTheStepInterface_When_TheBranchCanStayAStep(string member)
    {
        // arrange
        var source = $"public static class Outside {{ {member} }}";
        var run = Compile(source);
        var fixedRun = Compile(source.Replace("Load(1)", "(IStep<Project>)Load(1)", StringComparison.Ordinal));

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM205", issue.Id);
        Assert.Contains("'(IStep<Project>)Load(1)'", issue.GetMessage(), StringComparison.Ordinal);
        fixedRun.AssertValid();
        Assert.Empty(await fixedRun.AnalyzeAsync());
    }

    [Theory]
    [InlineData("(Load(1) ?? Ok(p)).IsOk", "Load(1)", false)]
    [InlineData("(Load(1) ?? Ok(p)).IsOk", "Load(1)", true)]
    [InlineData("Ok(Load(1)).IsOk", "Ok(Load(1))", false)]
    [InlineData("Ok(Load(1)).IsOk", "Ok(Load(1))", true)]
    public async Task Analyze_Should_ReportTheAuthoredUseOnce_When_AConditionIsCopiedToThePlan(
        string condition,
        string expression,
        bool referenced)
    {
        // arrange
        const string library = "namespace Projects;\n" + Source;
        var run = new CompilationTest(
            $$"""
            using Foam;
            using Projects;
            using static Foam.Flow;
            using static Projects.SExtensions;

            namespace App;

            [Step] public sealed partial record Case(int Id)
            {
                private IStep<Project> Execute() => Load(Id).Then(p => {{condition}} ? Ok(p) : Load(2));
            }
            """,
            reference: referenced
                ? new CompilationTest(library, "Projects", withImplementationOutput: true).Run().EmitReference()
                : null,
            withImplementationOutput: true);
        if (!referenced)
        {
            run.Add(library, "Projects.cs");
        }
        var compiled = run.Run();
        var token = TestContext.Current.CancellationToken;

        // act
        var issues = await compiled.AnalyzeAsync();
        var sites = issues.Select(issue =>
            (
                issue.Id,
                issue.Location.SourceTree!.FilePath,
                issue.Location.GetMappedLineSpan().Path,
                issue.Location.SourceTree.GetText(token).ToString(issue.Location.SourceSpan))
        );

        // assert
        Assert.Equal([("FOAM205", "Steps.cs", "Steps.cs", expression)], sites);
    }

    [Theory]
    [InlineData("Result<Project>")]
    [InlineData("var")]
    public async Task Analyze_Should_SuggestRunningTheStep_When_TheValueMustBeAResult(string localType)
    {
        // arrange
        var member = $$"""
            public static class Outside
            {
                public static Result<Project> Pick(bool first)
                {
                    {{localType}} value = first ? Load(1) : Ok(new Project(2));
                    return value;
                }
            }
            """;
        var run = Compile(member);
        var cast = Compile(member.Replace("? Load(1)", "? (IStep<Project>)Load(1)", StringComparison.Ordinal));
        var executed = Compile(
            member
                .Replace("Result<Project> Pick", "async Task<Result<Project>> Pick", StringComparison.Ordinal)
                .Replace(
                    "? Load(1)",
                    "? await new StepExecutor().ExecuteAsync<Project>(Load(1))",
                    StringComparison.Ordinal));

        // act
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Contains(
            cast.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static d => d.Id == "CS0266");
        Assert.Equal("FOAM205", issue.Id);
        Assert.Contains(
            "Run the step with 'IStepExecutor.ExecuteAsync' and use its result.",
            issue.GetMessage(),
            StringComparison.Ordinal);
        executed.AssertValid();
        Assert.Empty(await executed.AnalyzeAsync());
    }

    [Fact]
    public async Task Analyze_Should_LeaveTheValueAlone_When_TheQueryHasAnExplicitRangeType()
    {
        // arrange
        var run = Compile(
            """
            public static class Outside
            {
                public static IEnumerable<Result<Project>> Read(object[] items)
                    => from Result<Project> item in items select item;
            }
            """);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
    }

    private static RunResult Compile(string source)
        => new CompilationTest(Source + "\n" + source, withImplementationOutput: true).Run(allowAuthoredErrors: true);
}
