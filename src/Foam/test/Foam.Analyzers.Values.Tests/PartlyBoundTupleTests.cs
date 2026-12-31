using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Before the factories exist, C# knows the constant in <c>Ok((value, 3))</c>, but not the value of an earlier step.
/// Every operation that passes such a tuple on must take its type from the plan.
/// </summary>
public sealed class PartlyBoundTupleTests
{
    private const string Library = """
        using Foam;
        using static Foam.Flow;
        namespace Shared;
        public static partial class S
        {
            [Step] public partial record Imported<T>(IStep<T> Child)
            {
                private IStep<T> Execute() => Child.Map(v => (v, 1)).Map(p => p.v);
            }
        }
        """;

    private const string Steps = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Foam;
        using Foam.Resilience;
        using Shared;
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
            [Step] public partial record Keep<T, U>(IStep<T> Child, U Other)
            {
                private IStep<T> Execute() => Child.Map(v => v);
            }
            [Step] public partial record Pair(IStep<(int, int)> Child)
            {
                private IStep<(int, int)> Execute() => Child;
            }
        }

        """;

    // Each operation receives the tuple from a lambda without a parameter type.
    [Theory]
    [InlineData("Boxed({child}).Map(p => p.v + p.Item2)")]
    [InlineData("WhenAll({child}, Later(1)).Map((p, n) => p.v + p.Item2)")]
    [InlineData("Boxed(Using(Later(1), r => {child}, r => Ok())).Map(p => p.v + p.Item2)")]
    [InlineData("WhenAll(Using(Later(1), r => {child}, r => Ok()), Later(1)).Map((p, n) => p.v + p.Item2)")]
    [InlineData("Using(Later(1), r => {child}, r => Ok()).Map(p => p.v + p.Item2)")]
    [InlineData("Boxed(Provide({child}, new Resource())).Map(p => p.v + p.Item2)")]
    [InlineData("WhenAll(Provide({child}, new Resource()), Later(1)).Map((p, n) => p.v + p.Item2)")]
    [InlineData("Provide({child}, new Resource()).Map(p => p.v + p.Item2)")]
    [InlineData("Boxed({child}.Finally(Ok())).Map(p => p.v + p.Item2)")]
    [InlineData("WhenAll({child}.Finally(Ok()), Later(1)).Map((p, n) => p.v + p.Item2)")]
    [InlineData("{child}.Finally(Ok()).Map(p => p.v + p.Item2)")]
    [InlineData("WhenAll(Later(1), {child}, Boxed({child})).Map((m, p, q) => p.v + q.Item2)")]
    [InlineData("Boxed({child}.Retry(On<Busy>(Recurs(1)))).Map(p => p.v + p.Item2)")]
    [InlineData("WhenAll({child}.Timeout(TimeSpan.FromMinutes(1)), Later(1)).Map((p, n) => p.v + p.Item2)")]
    [InlineData("Boxed({child}).Retry(On<Busy>(Recurs(1))).Map(p => p.v + p.Item2)")]
    [InlineData("Keep({child}, 1).Map(p => p.v + p.Item2)")]
    [InlineData("Shared.S.Imported({child}).Map(p => p.v + p.Item2)")]
    [InlineData("{child}.Imported().Map(p => p.v + p.Item2)")]
    [InlineData("Boxed(Later(1).Then(c => c == 1 ? {child} : {child})).Map(p => p.v + p.Item2)")]
    [InlineData("Boxed({child}.Map(p => p)).Map(p => p.v + p.Item2)")]
    [InlineData("Boxed(from p in {child} let q = p select q).Map(p => p.v + p.Item2)")]
    [InlineData("Boxed({child}.Then(p => Ok(p))).Map(p => p.v + p.Item2)")]
    [InlineData("{child}.Then(p => Later(1).Map(q => p)).Map(p => p.v + p.Item2)")]
    [InlineData("{child}.Then(p => p switch { (var x, var y) => Ok((x, y)) }).Map(p => p.x + p.y)")]
    public async Task Generate_Should_PassTheLinkedTypeOn_When_AChildReturnsAPartlyBoundTuple(string body)
        => await AssertRunsAsync(body.Replace("{child}", "Later(2).Then(v => Ok((v, 3)))", StringComparison.Ordinal));

    // The position of the value, the names and the nesting of the tuple.
    [Theory]
    [InlineData("Later(3).Then(v => Ok((2, v)))", "p.Item1 + p.v")]
    [InlineData("Later(2).Then(v => Ok((v, v + 1)))", "p.v + p.Item2")]
    [InlineData("Later(2).Then(v => Ok((A: v, B: 3)))", "p.A + p.B")]
    [InlineData("Later(2).Then(v => Ok((v, 3, \"text\")))", "p.v + p.Item2")]
    [InlineData("Later(2).Then(v => Ok((1, v, 2)))", "p.Item1 + p.v + p.Item3")]
    [InlineData("Later(2).Then(v => Later(1).Then(w => Ok((v, (w, 2)))))", "p.v + p.Item2.w + p.Item2.Item2")]
    [InlineData("Later(2).Then(v => Ok((v, 3))).Then(p => Ok((p, 1)))", "p.p.v + p.p.Item2")]
    public async Task Generate_Should_PassTheLinkedTypeOn_When_TheTupleHasAnotherShape(string child, string sum)
    {
        await AssertRunsAsync($"Boxed({child}.Finally(Ok())).Map(p => {sum})");
        await AssertRunsAsync($"WhenAll(Using(Later(1), r => {child}, r => Ok()), Later(1)).Map((p, n) => {sum})");
    }

    [Theory]
    [InlineData("Later(2).Then(v => Boxed(Ok((v, 3)))).Map(p => p.v + p.Item2)")]
    [InlineData("Later(2).Then(v => Boxed(Ok((v, 3)))).Finally(Ok()).Map(p => p.v + p.Item2)")]
    [InlineData("Later(2).Then(v => Shared.S.Imported(Ok((v, 3)))).Map(p => p.v + p.Item2)")]
    public async Task Generate_Should_PassTheLinkedTypeOn_When_AWrapperTakesTheTupleFromOk(string body)
        => await AssertRunsAsync(body);

    [Theory]
    // C# does not know the type S.Later.Error before the generator runs.
    [InlineData("Boxed(Later(2).Then(v => Ok((v, new List<S.Later.Error>()))).Finally(Ok())).Map(p => p.v + 3)")]
    [InlineData("Later(2).Then(v => Boxed(Ok((v, new List<S.Later.Error>())))).Map(p => p.v + 3)")]
    // The wrapper declares the type of its value.
    [InlineData("Pair(Later(2).Then(v => Ok((v, 3)))).Map(p => p.Item1 + p.Item2)")]
    public async Task Generate_Should_PassTheTupleOn_When_ItsTypeIsKnownOnlyAfterGeneration(string body)
        => await AssertRunsAsync(body);

    [Theory]
    [InlineData("Boxed({loop}.Map(l => l)).Map(l => {sum})")]
    [InlineData("Boxed(from l in {loop} select l).Map(l => {sum})")]
    [InlineData("Boxed(from l in {loop} let m = l select m).Map(l => {sum})")]
    [InlineData("{loop}.Then(l => Boxed(Later(1).Map(q => l))).Map(l => {sum})")]
    [InlineData("WhenAll({loop}.Map(l => l), Later(1)).Map((l, n) => {sum})")]
    [InlineData("WhenAll({loop}, Later(1)).Then(t => t switch { (var x, var y) => Ok((x, y)) }).Map(p => p.x).Map(l => {sum})")]
    public async Task Generate_Should_PassTheLinkedTypeOn_When_ALoopReturnsPartlyBoundTuples(string body)
    {
        var composition = "Later(2).Then(a => " + body + ")";
        await AssertRunsAsync(
            composition
                .Replace("{loop}", "ForEach(new[] { a }, i => Ok((i, 3)))", StringComparison.Ordinal)
                .Replace("{sum}", "l[0].i + l[0].Item2", StringComparison.Ordinal));
        await AssertRunsAsync(
            composition
                .Replace(
                    "{loop}",
                    "ForEach(new[] { a > 0 ? (a, 3) : (a, 1) }, i => Ok((i, 1)))",
                    StringComparison.Ordinal)
                .Replace("{sum}", "l[0].i.Item1 + l[0].i.Item2", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(
        "WhenAll(Later(2).Then(v => Ok((v, new { v }))), Later(1)).Map((p, n) => p.v)",
        "FOAM222",
        "(v, new { v })")]
    // The wrapper takes the tuple from Ok itself.
    [InlineData("Later(2).Then(v => Boxed(Ok((v, new { v })))).Map(p => p.v)", "FOAM222", "(v, new { v })")]
    public void Generate_Should_ReportTheValue_When_TheTupleCannotBePassedOn(string body, string id, string site)
    {
        // arrange
        var test = Read(body, BuildLibrary());

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(id, issue.Id);
        Assert.Equal(
            site,
            issue
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
    }

    private static async Task AssertRunsAsync(string body)
    {
        // arrange
        var library = BuildLibrary();
        var test = Read(body, library);

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 5, library);
    }

    private static byte[] BuildLibrary()
    {
        using var image = new MemoryStream();
        var library = new CompilationTest(Library, "Shared").Run();
        Assert.True(library.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        return image.ToArray();
    }

    private static CompilationTest Read(string body, byte[] library)
        => new(
            Steps
                + $$"""
                [Step] public partial record Read
                {
                    private IStep<int> Execute() => {{body}};
                }
                """,
            reference: MetadataReference.CreateFromImage(library),
            withResilience: true);
}
