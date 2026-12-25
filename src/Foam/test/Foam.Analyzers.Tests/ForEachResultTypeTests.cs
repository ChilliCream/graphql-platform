using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Before the factories exist, C# binds a loop over items without a type to the ForEach that collects nothing. The plan
/// must not take that result for the value of the loop.
/// </summary>
public sealed class ForEachResultTypeTests
{
    private const string Library = """
        using Foam;
        using static Foam.Flow;
        using static Shared.Steps;
        namespace Shared;
        [Step] public partial record Imported<T>(IStep<T> Child)
        {
            private IStep<T> Execute() => Child.Map(v => (v, 1)).Map(p => p.v);
        }
        """;

    private const string Steps = """
        using System;
        using System.Threading.Tasks;
        using Foam;
        using Foam.Resilience;
        using static Foam.Flow;
        using static Foam.Resilience.Schedule;
        using static Steps;
        public sealed record Busy;
        public sealed record Resource;
        [Step] public partial record Later(int Value)
        {
            private async Task<Result<int>> Execute()
            {
                await Task.Yield();
                return Value > 0 ? Ok(Value) : Error(new Busy());
            }
        }
        [Step] public partial record Signal
        {
            private async Task<Result<Unit>> Execute()
            {
                await Task.Yield();
                return Ok();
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

        """;

    public static MatrixTheoryData<string, string> Loops
        => new(
            [
                "Boxed({loop}).Map(l => string.Join(\",\", l))",
                "{loop}.Boxed().Map(l => string.Join(\",\", l))",
                "Keep({loop}, 1).Map(l => string.Join(\",\", l))",
                "Boxed(Boxed({loop})).Map(l => string.Join(\",\", l))",
                "Boxed({loop}.Map(l => l)).Map(l => string.Join(\",\", l))",
                "Boxed({loop}).Timeout(TimeSpan.FromMinutes(1)).Map(l => string.Join(\",\", l))",
                "{loop}.Timeout(TimeSpan.FromMinutes(1)).Map(l => string.Join(\",\", l))",
                "WhenAll({loop}, Later(1)).Map((l, m) => string.Join(\",\", l))",
                "WhenAll({loop}, Ok(1)).Map((l, m) => string.Join(\",\", l))",
                "Boxed(WhenAll({loop}, Later(1))).Map(p => string.Join(\",\", p.Item1))",
                "Boxed(Provide({loop}, new Resource())).Map(l => string.Join(\",\", l))",
                "Using({loop}, l => Later(l.Length), l => Ok()).Map(l => l > 0 ? \"(3, 4)\" : \"\")",
                "Boxed(Using(Later(1), r => {loop}, r => Ok())).Map(l => string.Join(\",\", l))",
                "Boxed({loop}.Finally(Ok())).Map(l => string.Join(\",\", l))"
            ],
            [
                "ForEach(new[] { a > 0 ? (a, b) : (a, 1) }, i => Ok(i))",
                "ForEach(new[] { a switch { 3 => (a, b), _ => (1, 2) } }, i => Ok(i))",
                "ForEach(new[] { ((int, int)?)null ?? (a, b) }, i => Ok(i))"
            ]);

    [Theory]
    [MemberData(nameof(Loops))]
    public async Task Generate_Should_CollectTheItems_When_TheItemTypeIsKnownOnlyAfterLinking(string body, string loop)
    {
        // arrange
        var test = Read(body.Replace("{loop}", loop, StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 1);
    }

    [Theory]
    [InlineData("{loop}.Map(l => (l, 1)).Map(p => string.Join(\",\", p.l))")]
    [InlineData("{loop}.Map(l => new[] { l }).Map(p => string.Join(\",\", p[0]))")]
    [InlineData("Boxed({loop}.Map(l => (l, 1))).Map(p => string.Join(\",\", p.l))")]
    [InlineData("{loop}.Then(l => Ok((l, 1))).Map(p => string.Join(\",\", p.l))")]
    [InlineData("Using({loop}, l => Ok((l, 1)), l => Ok()).Map(p => string.Join(\",\", p.l))")]
    [InlineData("(from l in {loop} select (l, 1)).Map(p => string.Join(\",\", p.l))")]
    [InlineData("from l in {loop} let m = l let n = (m, 1) select string.Join(\",\", n.m)")]
    [InlineData("{loop}.Then(l => l is var x ? Ok((x, 1)) : Ok((x, 2))).Map(p => string.Join(\",\", p.x))")]
    [InlineData("{loop}.Then(l => l switch { var x => Ok((x, 1)) }).Map(p => string.Join(\",\", p.x))")]
    public async Task Generate_Should_ComputeTheType_When_AProjectionTakesInTheItems(string body)
    {
        // arrange
        var loop = "ForEach(new[] { a > 0 ? (a, b) : (a, 1) }, i => Ok(i))";
        var test = Read(body.Replace("{loop}", loop, StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 1);
    }

    // C# knows the 1 in Ok((i, 1)) before generation, but not the i.
    [Theory]
    [InlineData("Boxed({loop}).Map(l => {text})")]
    [InlineData("Boxed(Boxed({loop})).Map(l => {text})")]
    [InlineData("WhenAll({loop}, Later(1)).Map((l, m) => {text})")]
    [InlineData("WhenAll(Boxed({loop}), Later(1)).Map((l, m) => {text})")]
    [InlineData("Boxed(WhenAll({loop}, Later(1))).Map(p => p.Item1).Map(l => {text})")]
    public async Task Generate_Should_LinkTheType_When_TheBodyIsKnownInPart(string body)
    {
        // arrange
        var loop = "ForEach(new[] { a > 0 ? (a, b) : (a, 1) }, i => Ok((i, 1)))";
        var text = "string.Join(\",\", l) == \"((3, 4), 1)\" ? \"(3, 4)\" : \"\"";
        var test = Read(
            body.Replace("{loop}", loop, StringComparison.Ordinal).Replace("{text}", text, StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 1);
    }

    [Fact]
    public void Generate_Should_AskForTheTypeArguments_When_AStepTakesInTheItems()
    {
        // arrange
        var test = Read(
            "ForEach(new[] { a > 0 ? (a, b) : (a, 1) }, i => Ok(i)).Then(l => Keep(Later(1), l)).Map(k => \"(3, 4)\")");

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", issue.Id);
        Assert.Contains("Specify the type arguments explicitly", issue.GetMessage(null), StringComparison.Ordinal);
        AssertCompiles(run);
    }

    // A loop without results beside such a loop has the type Unit in earnest.
    [Theory]
    [InlineData("Boxed(ForEach(new[] { a, b }, i => Signal())).Map(u => \"(3, 4)\")")]
    [InlineData("Boxed(ForEach(new[] { a, b }, i => Ok())).Map(u => \"(3, 4)\")")]
    [InlineData("Boxed(Using(Ok(), u => Ok(u), u => Ok(u))).Map(u => \"(3, 4)\")")]
    [InlineData("WhenAll(Using(Ok(), u => Ok(u), u => Ok(u)), Ok(1)).Map((u, n) => \"(3, 4)\")")]
    [InlineData(
        "Boxed(Signal()).Then(u => ForEach(new[] { a > 0 ? (a, b) : (a, 1) }, i => Ok(i))).Map(l => string.Join(\",\", l))")]
    [InlineData(
        "WhenAll(Boxed(Signal()), Boxed(ForEach(new[] { a > 0 ? (a, b) : (a, 1) }, i => Ok(i)))).Map((u, l) => string.Join(\",\", l))")]
    public async Task Generate_Should_KeepUnit_When_AStepReturnsNoValue(string body)
    {
        // arrange
        var test = Read(body);

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 1);
    }

    // Each link reads its variable twice. Following every read would take twice as long per link.
    [Fact]
    public async Task Generate_Should_FollowAVariableOnce_When_EveryLinkReadsItTwice()
    {
        // arrange
        var links = string.Concat(Enumerable.Repeat(".Then(u => Ok((u, u).Item1))", 40));
        var test = Read($"Ok(){links}.Map(u => \"(3, 4)\")");

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 1);
    }

    [Theory]
    [InlineData("Boxed({loop}).Map(l => \"(3, 4)\")")]
    [InlineData("WhenAll({loop}, Later(1)).Map((l, m) => \"(3, 4)\")")]
    public void Generate_Should_CompileTheLoop_When_AParallelLoopRunsOneItemAtATime(string body)
    {
        // arrange
        var loop = "ParallelForEach(new[] { a > 0 ? (a, b) : (b, a) }, i => Ok(i))";
        var test = Read(body.Replace("{loop}", loop, StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM226", Assert.Single(run.GeneratorDiagnostics).Id);
        AssertCompiles(run);
    }

    // The factory of a referenced wrapper exists, so C# already guesses its type argument. The plan has the right one.
    [Fact]
    public async Task Generate_Should_UseTheTypeOfTheLoop_When_AReferencedWrapperTakesItAsAnArgument()
    {
        // arrange
        var library = BuildLibrary();
        var test = Read(
            "Shared.Steps.Imported(ForEach(new[] { a > 0 ? (a, b) : (a, 1) }, i => Ok(i))).Map(l => string.Join(\",\", l))",
            library);

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 1, library);
    }

    // The extension call needs the type argument that C# selects.
    [Fact]
    public void Generate_Should_RejectTheCall_When_AReferencedWrapperExtendsTheLoop()
    {
        // arrange
        const string call = "ForEach(new[] { a > 0 ? (a, b) : (a, 1) }, i => Ok(i)).Imported()";
        var test = Read(call + ".Map(l => string.Join(\",\", l))", BuildLibrary());

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", issue.Id);
        Assert.Contains($"'{call}'", issue.GetMessage(null), StringComparison.Ordinal);
        AssertCompiles(run);
    }

    [Theory]
    [InlineData("Shared.Steps.Imported(Signal()).Then(u => {loop}).Map(l => string.Join(\",\", l))")]
    [InlineData("{loop}.Then(l => Shared.Steps.Imported(Signal())).Map(u => \"(3, 4)\")")]
    [InlineData("Shared.Steps.Imported({loop}.Then(l => Ok())).Map(u => \"(3, 4)\")")]
    [InlineData("Shared.Steps.Imported(ForEach(new[] { 1, 2 }, i => Ok())).Map(u => \"(3, 4)\")")]
    [InlineData("Shared.Steps.Imported(from l in {loop} from u in Ok() select u).Map(u => \"(3, 4)\")")]
    [InlineData("Signal().Then(u => {loop}.Then(l => Shared.Steps.Imported(Ok(u)))).Map(u => \"(3, 4)\")")]
    [InlineData("Using(Ok(), u => {loop}, u => Shared.Steps.Imported(Ok(u))).Map(l => string.Join(\",\", l))")]
    [InlineData(
        "Shared.Steps.Imported<(System.Collections.Immutable.ImmutableArray<(int, int)>, Unit)>(WhenAll({loop}, Signal())).Map(p => string.Join(\",\", p.Item1))")]
    public async Task Generate_Should_KeepUnit_When_AReferencedWrapperDoesNotReadTheLoop(string body)
    {
        // arrange
        var library = BuildLibrary();
        var loop = "ForEach(new[] { a > 0 ? (a, b) : (a, 1) }, i => Ok(i))";
        var test = Read(body.Replace("{loop}", loop, StringComparison.Ordinal), library);

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 1, library);
    }

    [Fact]
    public async Task Generate_Should_LinkTheType_When_AReferencedWrapperReceivesAQueryOverTheLoop()
    {
        // arrange
        var library = BuildLibrary();
        var loop = "ForEach(new[] { a > 0 ? (a, b) : (a, 1) }, i => Ok(i))";
        var query = $"from l in {loop} from u in Signal() select (l, u)";
        var test = Read($"Shared.Steps.Imported({query}).Map(p => string.Join(\",\", p.l))", library);

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 1, library);
    }

    private static void AssertCompiles(RunResult run)
        => Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

    private static byte[] BuildLibrary()
    {
        using var image = new MemoryStream();
        var library = new CompilationTest(Library, "Shared").Run();
        Assert.True(library.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        return image.ToArray();
    }

    private static CompilationTest Read(string body, byte[]? library = null)
        => new(
            (library is null ? "" : "using Shared;\n")
                + Steps
                + $$"""
                [Step] public partial record Read
                {
                    private IStep<int> Execute()
                        => Later(3).Then(a => Later(4).Then(b => {{body}})).Map(text => text == "(3, 4)" ? 1 : 0);
                }
                """,
            reference: library is null ? null : MetadataReference.CreateFromImage(library),
            withResilience: true);
}
