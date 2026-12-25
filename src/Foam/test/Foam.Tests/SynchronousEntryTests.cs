using static Foam.Flow;
using static Foam.Tests.SynchronousEntries.Steps;

namespace Foam.Tests.SynchronousEntries;

// A synchronous step throws directly from its own RunAsync and leaves its AsyncLocal writes there. Code that hands the
// step to the runtime sees neither.
public sealed class SynchronousEntryTests
{
    internal static readonly AsyncLocal<string?> Ambient = new();

    [Theory]
    [InlineData("invoke", false)]
    [InlineData("invoke", true)]
    [InlineData("runtime", false)]
    [InlineData("runtime", true)]
    public async Task ExecuteAsync_Should_ReportThroughTheTask_When_ASynchronousStepThrows(string entry, bool observed)
    {
        // arrange
        var context = CreateContext(observed);

        // act
        var pending = Start(entry, ThrowAtOnce(), context);
        var error = await Assert.ThrowsAsync<IOException>(() => pending.AsTask());

        // assert
        Assert.Equal("at once", error.Message);
    }

    [Theory]
    [InlineData("invoke", false)]
    [InlineData("invoke", true)]
    [InlineData("runtime", false)]
    [InlineData("runtime", true)]
    public async Task ExecuteAsync_Should_KeepTheCallersAmbientValue_When_ASynchronousStepWritesIt(
        string entry,
        bool observed)
    {
        // arrange
        var context = CreateContext(observed);
        Ambient.Value = "caller";

        // act
        var pending = Start(entry, WriteAmbient("step"), context);
        var afterwards = Ambient.Value;
        var result = await pending;

        // assert
        Assert.Equal(("step", "caller"), (result.Value, afterwards));
    }

    [Fact]
    public async Task InvokeAsync_Should_LetTheCallerWaitForBothSteps_When_TheSecondThrowsAtOnce()
    {
        // arrange
        var finish = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        // act
        var pending = new StepExecutor()
            .ExecuteAsync<string>(StartBoth(finish.Task), TestContext.Current.CancellationToken)
            .AsTask();
        var waits = !pending.IsCompleted;
        finish.SetResult("first");
        var error = await Assert.ThrowsAsync<IOException>(() => pending);

        // assert
        Assert.True(waits);
        Assert.Equal("at once", error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_Should_KeepTheAmbientValueOfTheComposition_When_ItRunsAStepItDoesNotKnow(
        bool compiled)
    {
        // arrange
        var plan = compiled ? RunUnknown.Plan : RunUnknown.Plan.RewriteWithoutCompiledMethods();
        Ambient.Value = "caller";

        // act
        var result = await StepRuntime.Default.RunAsync(plan, new RunUnknown(WriteAmbient("step")), default);

        // assert
        Assert.Equal("caller", result.Value);
    }

    private static StepContext CreateContext(bool observed)
        => (observed ? new StepRuntime(new SilentListener()) : StepRuntime.Default).CreateContext();

    private static ValueTask<Result<string>> Start(string entry, IStep<string> step, StepContext context)
        => entry == "invoke" ? context.InvokeAsync(step) : context.Runtime.ExecuteAsync(step, context);

    private sealed class SilentListener : StepListener
    {
        public override bool CanHandle(StepInfo step) => true;

        public override IDisposable Execute(StepInfo step) => new MemoryStream();
    }
}

[Step]
internal sealed partial record ThrowAtOnce
{
    private string Execute() => throw new IOException("at once");
}

[Step]
internal sealed partial record WriteAmbient(string Value)
{
    private string Execute() => SynchronousEntryTests.Ambient.Value = Value;
}

[Step]
internal sealed partial record ReadAmbient
{
    private string Execute() => SynchronousEntryTests.Ambient.Value ?? "none";
}

[Step]
internal sealed partial record WaitFor(Task<string> Value)
{
    private async Task<string> Execute() => await Value;
}

[Step]
internal sealed partial record StartBoth(Task<string> First)
{
    private async Task<string> Execute(StepContext context)
    {
        var first = context.InvokeAsync(WaitFor(First)).AsTask();
        var second = context.InvokeAsync(ThrowAtOnce()).AsTask();
        await Task.WhenAll(first, second);
        return "both";
    }
}

[Step]
internal sealed partial record RunUnknown(IStep<string> Next)
{
    private IStep<string> Execute() => Next.Then(_ => ReadAmbient());
}
