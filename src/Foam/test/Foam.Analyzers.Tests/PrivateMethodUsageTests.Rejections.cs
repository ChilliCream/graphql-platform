using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class PrivateMethodUsageTests
{
    [Theory]
    [InlineData("Find(Id).Map(n => n.Nope)", "CS1061", "")]
    [InlineData("Load(Id).Map(n => n.Nope)", "CS1061", "")]
    [InlineData("Find(Id).Then(n => new Read(\"wrong\"))", "CS1503", "")]
    [InlineData("Load(Id).Then(n => new Read(\"wrong\"))", "CS1503", "")]
    [InlineData("Find(Id).Nope()", "CS1061", "FOAM201")]
    [InlineData("Load(Id).Nope()", "CS1061", "FOAM201")]
    [InlineData("Ok(Id).Map(n => Find(n).IsOk ? n : 0)", null, "FOAM205")]
    [InlineData("Ok(Id).Map(n => Load(n).GetHashCode())", null, "FOAM231")]
    [InlineData("Id > 0 ? Find(Id).Map(n => n.Nope) : Ok(Id).Map(n => Find(n).IsOk ? n : 0)", "CS1061", "FOAM205")]
    [InlineData("Id > 0 ? Load(Id).Map(n => n.Nope) : Ok(Id).Map(n => Load(n).GetHashCode())", "CS1061", "FOAM231")]
    public async Task Analyze_Should_UseTheCompilerError_When_AChainDoesNotBind(
        string body,
        string? compilerId,
        string expected)
    {
        // arrange
        var test = Create(
            """
            private Result<int> Find(int n) => Ok(n);
            private IStep<int> Load(int n) => Ok(n);
            """,
            $"=> {body};");

        // act
        var run = test.Run(allowAuthoredErrors: compilerId is not null);
        var issues = await run.AnalyzeAsync();
        var compiler = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic =>
                diagnostic.Severity == DiagnosticSeverity.Error
                && diagnostic.Location.SourceTree is { } tree
                && run.Input.SyntaxTrees.Contains(tree)
            );

        // assert
        Assert.Equal(compilerId is null ? [] : [compilerId], compiler.Select(static diagnostic => diagnostic.Id));
        Assert.Equal(
            expected.Split(',', StringSplitOptions.RemoveEmptyEntries),
            issues.Select(static issue => issue.Id));
    }

    [Theory]
    [InlineData("Child is null ? Ok(1) : Ok(2)", true)]
    [InlineData("Ok(nameof(Child).Length)", false)]
    public async Task Analyze_Should_ReportOnlyTheChildUse_When_APrivateMethodInspectsAWrapperChild(
        string body,
        bool rejected)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""
                [Step] public sealed partial record Wrap<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Load().Then(_ => Child);
                    private IStep<int> Load() => {{body}};
                }
                """,
            withImplementationOutput: true);

        // act
        var issues = await Analyze(test);

        // assert
        if (rejected)
        {
            var issue = Assert.Single(issues);
            Assert.Equal(("FOAM231", "Load", "Child"), (issue.Id, issue.Member, issue.Text));
            Assert.Equal(
                "'Shop.Wrap.Load' uses the child step 'Child'. Only 'Execute' of a wrapper can use its child. "
                    + "Move that part into 'Execute'. "
                    + Help("FOAM231"),
                issue.Message);
        }
        else
        {
            Assert.Empty(issues);
        }
    }

    [Theory]
    [InlineData("new Read(Id).Map(Load).Map(_ => Id)")]
    [InlineData("new Read(Id).Select(Load).Map(_ => Id)")]
    [InlineData("Ok(Id).Map(Load).Map(_ => Id)")]
    [InlineData("Ok(Id).Select(Load).Map(_ => Id)")]
    [InlineData("from n in Ok(Id).Map(Load) select Id")]
    [InlineData("Ok(Id).Then(n => Ok(n).Map(Load).Map(_ => Id))")]
    [InlineData("Id > 0 ? Ok(Id).Select(Load).Map(_ => Id) : Ok(Id)")]
    [InlineData("Ok(Id).Then(Load)", false)]
    public async Task Analyze_Should_ReportOnlyTheUsageError_When_MapTakesAPrivateMethodGroup(
        string body,
        bool rejected = true)
    {
        // arrange
        var test = Create("private IStep<int> Load(int n) => new Read(n);", $"=> {body};");

        // act
        var issues = await Analyze(test);

        // assert
        if (rejected)
        {
            var issue = Assert.Single(issues);
            Assert.Equal(("FOAM231", "Execute", "Load"), (issue.Id, issue.Member, issue.Text));
        }
        else
        {
            Assert.Empty(issues);
        }
    }

    [Theory]
    [InlineData("(this with { }).Load()", "FOAM231")]
    [InlineData("Load()", "FOAM212")]
    public async Task Analyze_Should_NotInventABindingError_When_AReceiverRejectsThePrivateBody(string call, string id)
    {
        // arrange
        var test = Create("private IStep<int> Load() => Elsewhere.Load();", $"=> {call};");

        // act
        var issues = await Analyze(test);

        // assert
        Assert.Equal(id, Assert.Single(issues).Id);
    }

    [Theory]
    [InlineData("new Read(Id).Then(n => Helper(n))")]
    [InlineData("from n in new Read(Id) from m in Helper(n) select m")]
    [InlineData("new Read(Id).Then(Helper)")]
    [InlineData("new Read(Id).Then(n => Concrete(n))")]
    [InlineData("new Read(Id).Then(Concrete)")]
    [InlineData("new Read(Id).Then(n => Helpers.Make(n))")]
    [InlineData("new Read(Id).Then(Helpers.Make)")]
    [InlineData("new Read(Id).Then(n => n.FromValue())")]
    [InlineData("new Read(Id).Then(n => new Helpers().MakeInstance(n))")]
    [InlineData("new Read(Id).Then(n => Deferred(n))")]
    public async Task Analyze_Should_ExplainTheHelper_When_ItsArgumentComesFromThePlan(string body)
    {
        // arrange
        var test = Create(
            """
            public IStep<int> Helper(int value) => Ok(value);
            public Read Concrete(int value) => new(value);
            private Func<int, IStep<int>> Deferred => Helper;
            """,
            $"=> {body};");
        test.Add(
            """
            using Foam;
            using static Foam.Flow;
            namespace Shop;
            public sealed class Helpers
            {
                public static IStep<int> Make(int value) => Ok(value);
                public IStep<int> MakeInstance(int value) => Ok(value);
            }
            public static class HelperExtensions
            {
                public static IStep<int> FromValue(this int value) => Ok(value);
            }
            """,
            "Helpers.cs");

        // act
        var issues = await Analyze(test);

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM212", issue.Id);
        Assert.Contains(
            "Make it a private method of this record, or a '[Step]' record.",
            issue.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, true, true, false, "FOAM231")]
    [InlineData(false, true, true, false, "")]
    [InlineData(false, false, true, false, "FOAM401")]
    [InlineData(true, false, false, true, "FOAM410")]
    [InlineData(true, true, true, true, "FOAM231,FOAM410")]
    [InlineData(false, true, true, true, "FOAM231")]
    public async Task Analyze_Should_KeepTheRelevantGuardError_When_AHelperDeclarationBlocksThePlan(
        bool byReference,
        bool prove,
        bool compose,
        bool useOutside,
        string expected)
    {
        // arrange
        var modifier = byReference ? "in " : "";
        var expression =
            !compose ? "Ok(Id)"
            : prove ? "new Approve(Id).Then(n => Load(n))" : "Load(Id)";
        var test = Create(
            $$"""
            private IStep<int> Load({{modifier}}int n) => new Write(n);
            {{(useOutside ? "public IStep<int> Outside() => Load(Id);" : "")}}
            """,
            $"=> {expression};");
        test.Add(
            """
            using Foam;
            namespace Shop;
            [Step] public sealed partial record Approve(int Id)
            {
                [return: Proves<Checked>]
                private int Execute() => Id;
            }
            """,
            "Approve.cs");

        // act
        var issues = await Analyze(test);

        // assert
        Assert.Equal(
            expected.Split(',', StringSplitOptions.RemoveEmptyEntries),
            issues.Select(static issue => issue.Id));
    }

    [Theory]
    [InlineData("private partial IStep<int> Load(); private partial IStep<int> Load() => Ok(Id);", "Load()", "partial")]
    [InlineData(
        "private IStep<int> _value = Ok(1); private ref IStep<int> Load() => ref _value;",
        "Load()",
        "by reference")]
    [InlineData("private IStep<int> Load(params int[] values) => Ok(values.Length);", "Load(1, 2)", "array or a list")]
    public async Task Analyze_Should_NameTheRejectedDeclarationForm_When_TheHelperIsAlreadyPrivate(
        string members,
        string call,
        string advice)
    {
        // arrange
        var test = Create(members, $"=> {call};");

        // act
        var issues = await Analyze(test);

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM231", "Load"), (issue.Id, issue.Member));
        Assert.Contains(advice, issue.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "FOAM101")]
    [InlineData("partial ", null)]
    public async Task Analyze_Should_NotInventABindingError_When_TheOperationDeclarationIsInvalid(
        string modifier,
        string? id)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""
                [Step] public sealed {{modifier}}record Run(int Id)
                {
                    private IStep<int> Execute() => Load(Id);
                    private IStep<int> Load(int n) => new Read(n);
                }
                """,
            withImplementationOutput: true);

        // act
        var issues = await Analyze(test, allowAuthoredErrors: id is not null);

        // assert
        Assert.Equal(id is null ? [] : [id], issues.Select(static issue => issue.Id));
    }

    [Theory]
    [InlineData("this?.Load(Id)", "without '?.'")]
    [InlineData("Load(Id) ?? Ok(Id)", "never returns null")]
    public async Task Analyze_Should_NameTheNullOperator_When_ItWrapsAPrivatePlanCall(string expression, string advice)
    {
        // arrange
        var test = Create("private IStep<int> Load(int n) => Ok(n);", $"=> {expression};");

        // act
        var issues = await Analyze(test);

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM201", issue.Id);
        Assert.Contains(advice, issue.Message, StringComparison.Ordinal);
    }
}
