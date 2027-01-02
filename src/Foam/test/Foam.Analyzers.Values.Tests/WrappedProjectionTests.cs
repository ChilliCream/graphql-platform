using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// The value type of a projection with an untyped lambda is known only after linking, also to everything around it.
/// </summary>
public sealed class WrappedProjectionTests
{
    private const string Steps = """
        using System;
        using System.Threading.Tasks;
        using Foam;
        using Foam.Resilience;
        using static Foam.Flow;
        using static Foam.Resilience.Schedule;
        using static SExtensions;
        public sealed record Busy;
        public sealed record Resource;
        public static partial class S
        {
            [Step] public partial record Later(int Value)
            {
                private async Task<Result<int>> Execute()
                {
                    await Task.Yield();
                    return Value > 0 ? Ok(Value) : Error(new Busy());
                }
            }
            [Step] public partial record Boxed<T>(IStep<T> Child)
            {
                private IStep<T> Execute() => Child.Map(v => (v, 1)).Map(p => p.v);
            }
            [Step] public partial record Pass<T>(IStep<T> Child)
            {
                private IStep<T> Execute() => Child;
            }
            [Step] public partial record Keep<T, U>(IStep<T> Child, U Other)
            {
                private IStep<T> Execute() => Child.Map(v => v);
            }
        }

        """;

    public static MatrixTheoryData<string, string> ResilienceCalls
        => new(
            [
                "Boxed(Later(2).Map(v => v + 3){wrap})",
                "Boxed(Later(2).Map(v => v + 3)){wrap}",
                "Boxed(Later(2).Map(v => v + 3){wrap}){wrap}",
                "Boxed<int>(Later(2).Map(v => v + 3){wrap}){wrap}",
                "Boxed((from a in Later(2) select a + 3){wrap})",
                "Boxed(from a in Later(2) select a + 3){wrap}",
                "Boxed((from a in Later(2) from b in Later(3) select a + b){wrap}){wrap}",
                "Boxed(Later(2).Map(v => (v, 3)){wrap}).Map(p => p.v + p.Item2)",
                "Boxed((from a in Later(2) select (a, 3)){wrap}){wrap}.Map(p => p.a + p.Item2)",
                "Boxed((from a in Later(2) let pair = (a, 3) select pair){wrap}){wrap}.Map(p => p.a + p.Item2)",
                "Boxed((from a in Later(2) let pair = (a, 3) select (pair, 1)){wrap}){wrap}.Map(p => p.pair.a + p.pair.Item2)",
                "Boxed(Later(2).Map(v => new[] { v, 3 }){wrap}).Map(items => items[0] + items[1])",
                "Boxed(Later(2).Map(v => v.ToString()){wrap}).Map(text => text.Length + 4)",
                "Boxed(Later(2).Map(v => v > 0 ? null : \"text\"){wrap}).Map(text => text is null ? 5 : 0)",
                "Boxed(Boxed(Later(2).Map(v => v + 3){wrap}))",
                "Boxed(Later(2).Map(v => v + 1){wrap}.Map(v => v + 2){wrap})",
                "Keep(Later(2).Map(v => v + 3){wrap}, \"other\"){wrap}",
                "Pass(Later(2).Map(v => v + 3){wrap}).Map(v => v)",
                "Pass<int>(Later(2).Map(v => v + 3){wrap}).Map(v => v)",
                "Later(2).Map(v => v + 3){wrap}.Boxed()",
                "Later(2).Map(v => v + 3){wrap}.Map(v => v)",
                "Later(2).Map(v => (v, 3)){wrap}.Map(p => p.v + p.Item2)",
                "Ok(2).Then(l => Boxed(Later(l).Map(v => v + 3){wrap}))"
            ],
            [".Retry(On<Busy>(Recurs(1)))", ".Timeout(TimeSpan.FromMinutes(1))"]);

    public static MatrixTheoryData<string, string> Places
        => new(
            [
                "WhenAll({child}, Later(1)).Map((a, b) => a)",
                "Validate(Later(1), {child}).Map(both => both.Item2)",
                "WhenAll(Validate({child}, Later(1)), Later(1)).Map((pair, c) => pair.Item1)",
                "Boxed(WhenAll({child}, Later(1))).Map(both => both.Item1)",
                "WhenAll(ForEach(new[] { 1, 2 }, i => {child}), Later(1)).Map((items, b) => items[1])",
                "ParallelForEach(new[] { 1, 2 }, i => {child}).Map(items => items[1])",
                "Using(Later(1), r => {child}, r => Ok()).Map(v => v)",
                "{child}.Finally(Ok()).Map(v => v)",
                "Provide({child}, new Resource()).Map(v => v)",
                "{child}.OrElse(e => Ok(1)).Map(v => v)",
                "from a in {child} from b in Later(1) select a",
                "Later(1).Then(c => (c == 1 ? {child} : {child}).Map(v => v))",
                "Later(1).Then(c => (c switch { var d when d > 0 => {child}, var e => {child} }).Map(v => v))"
            ],
            [
                "Boxed(Later(2).Map(v => v + 3))",
                "Boxed(Later(2).Map(v => v + 3).Timeout(TimeSpan.FromMinutes(1)))",
                "Boxed(Later(2).Map(v => v + 3)).Timeout(TimeSpan.FromMinutes(1))",
                "Pass(Later(2).Map(v => v + 3))",
                "Later(2).Map(v => v + 3).Timeout(TimeSpan.FromMinutes(1))"
            ]);

    [Theory]
    [MemberData(nameof(ResilienceCalls))]
    public async Task Generate_Should_ComputeTheType_When_AResilienceWrapperReceivesAnUntypedProjection(
        string body,
        string wrap)
    {
        // arrange
        var test = Read(body.Replace("{wrap}", wrap, StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 5);
    }

    [Theory]
    [MemberData(nameof(Places))]
    public async Task Generate_Should_PassTheComputedTypeOn_When_AnOperationContainsAnUntypedProjection(
        string body,
        string child)
    {
        // arrange
        var test = Read(body.Replace("{child}", child, StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 5);
    }

    [Theory]
    [InlineData("WhenAll(Later(2).Map(v => (v, 3)), Later(1)).Map((a, b) => a.v + a.Item2)")]
    [InlineData("Boxed(Later(2).Map(v => (v, 3))).Map(p => p.v + p.Item2)")]
    [InlineData("Using(Later(1), r => Later(2).Map(v => new[] { v, 3 }), r => Ok()).Map(items => items[0] + items[1])")]
    public async Task Generate_Should_PassTheComputedTypeOn_When_AnUntypedProjectionHasAnOpenShape(string body)
    {
        // arrange
        var test = Read(body);

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 5);
    }

    // With LINQ in scope a query over a step that is not generated yet has no type. Without it, the type has a hole.
    [Theory]
    [InlineData("")]
    [InlineData("using System.Linq;\n")]
    public async Task Generate_Should_ComputeTheType_When_AWrappedQuerySelectsALet(string linq)
    {
        // arrange
        var test = Read(
            "Boxed((from a in Later(2) let pair = (a, 3) select pair).Retry(On<Busy>(Recurs(1)))).Map(p => p.a + p.Item2)",
            linq);

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 5);
    }

    [Fact]
    public async Task Generate_Should_KeepTheType_When_AProjectionReturnsATypeThatFoamGenerates()
    {
        // arrange
        var test = Read(
            "WhenAll(Ok(5).Map(v => new System.Collections.Generic.List<S.Later.Error>()), Later(5)).Map((items, v) => v)");

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 5);
    }

    // The type argument that is written differs from the type of the child in the annotation or in the element names.
    [Theory]
    [InlineData(
        "Pass<string?>(Later(2).Map(v => v + \"\").Retry(On<Busy>(Recurs(1)))).Map(z => z is null ? 0 : 5)",
        "CallAsync<global::System.String?, global::S.Pass<string?>>")]
    [InlineData(
        "Pass<(int Left, int Right)>(Later(2).Map(v => (v, 3)).Retry(On<Busy>(Recurs(1)))).Map(p => p.Left + p.Right)",
        "CallAsync<(global::System.Int32 Left, global::System.Int32 Right), global::S.Pass<(int Left, int Right)>>")]
    public void Generate_Should_UseTheWrittenTypeArgument_When_AWrapperReceivesAnUntypedProjection(
        string body,
        string invocation)
    {
        // arrange
        var test = Read(body);

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        AssertCompiles(run);
        Assert.Contains(invocation, run.GetSource("Foam.PlanNodes.Read.0"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_Should_ForgiveNull_When_ALetIsOnlyPartlyBound()
    {
        // arrange
        var test = Read("from a in Later(2) from b in Later(3) let p = (a, new { b }.b) select p.a + p.b");

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 5);
        Assert.Contains(
            "return (((a, new { b }.b)))!;",
            run.GetSource("Foam.PlanNodes.Read.0"),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Provide({child}, new Resource())")]
    [InlineData("Provide(Provide({child}, new Resource()), new Busy())")]
    [InlineData("Boxed(Provide({child}, new Resource()))")]
    [InlineData("WhenAll(Provide({child}, new Resource()), Later(1))")]
    [InlineData("Using(Later(1), r => {child}, r => Ok())")]
    [InlineData("{child}.Finally(Ok())")]
    public async Task Generate_Should_PassTheValueOn_When_ItsTypeContainsATypeThatFoamGenerates(string operation)
    {
        // arrange
        var child = "Later(2).Map(v => (v, new System.Collections.Generic.List<S.Later.Error>()))";
        var test = Read(operation.Replace("{child}", child, StringComparison.Ordinal) + ".Map(z => 5)");

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        await GenericCompositionTests.AssertRunsAsync(run, 5);
    }

    [Theory]
    [InlineData("Boxed(Later(5).Map(v => new { v }).Retry(On<Busy>(Recurs(1)))).Map(p => p.v)")]
    [InlineData(
        "Boxed(Later(5).Map(v => new { v }).Retry(On<Busy>(Recurs(1)))).Retry(On<Busy>(Recurs(1))).Map(p => p.v)")]
    [InlineData("Boxed(Later(5).Map(v => new { v })).Retry(On<Busy>(Recurs(1))).Map(p => p.v)")]
    [InlineData("Boxed(Later(5).Map(v => new { v })).Map(p => p.v)")]
    [InlineData("Later(5).Map(v => new { v }).Retry(On<Busy>(Recurs(1))).Map(p => p.v)")]
    public void Generate_Should_ReportTheProjection_When_AWrappedValueHasAnAnonymousType(string body)
    {
        // arrange
        var test = Read(body);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        Assert.Equal(
            "new { v }",
            issue
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
    }

    [Theory]
    [InlineData(".Retry(On<Busy>(Recurs(1)))")]
    [InlineData(".Timeout(TimeSpan.FromMinutes(1))")]
    public async Task Generate_Should_NameTheType_When_AWrapperReceivesAClosedTypeOfAnExternAlias(string wrap)
    {
        // arrange
        var library = new CompilationTest("namespace Library; public record Box<T>(T Value);", "Payload").Run();
        using var image = new MemoryStream();
        Assert.True(library.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var bytes = image.ToArray();
        var test = new CompilationTest(
            "extern alias Payload;\n"
                + Steps
                + $$"""
                [Step] public partial record Read
                {
                    private IStep<int> Execute() => Later(5)
                        .Then(v => Boxed(Later(v).Then(w => Ok<Payload::Library.Box<int>>(new Payload::Library.Box<int>(w)))){{wrap}})
                        .Map(box => box.Value);
                }
                """,
            reference: MetadataReference.CreateFromImage(bytes).WithAliases(["Payload"]),
            withResilience: true);

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 5, bytes);
    }

    private static void AssertCompiles(RunResult run)
        => Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

    private static CompilationTest Read(string body, string usings = "")
        => new(
            usings
                + Steps
                + $$"""
                [Step] public partial record Read
                {
                    private IStep<int> Execute() => {{body}};
                }
                """,
            withResilience: true);
}
