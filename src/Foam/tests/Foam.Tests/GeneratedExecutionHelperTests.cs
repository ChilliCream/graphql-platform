using System.Runtime.CompilerServices;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class GeneratedExecutionHelperTests
{
    [Theory]
    [InlineData("Using")]
    [InlineData("Using4")]
    [InlineData("Finally4")]
    [InlineData("Provide")]
    public async Task RunAsync_Should_ReturnTheBodyResult_When_ACompiledSiteSuspends(string kind)
    {
        // arrange
        var gate = new TaskCompletionSource<Result<int>>();

        // act
        var pending = kind switch
        {
            "Using" => GeneratedExecutionHelpers.Using(new(gate.Task)),
            "Using4" => GeneratedExecutionHelpers.Using4(new(gate.Task)),
            "Finally4" => GeneratedExecutionHelpers.Finally4(new(gate.Task)),
            "Provide" => GeneratedExecutionHelpers.Provide(new(gate.Task)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        Assert.False(pending.IsCompleted);
        gate.SetResult(Ok(42));

        // assert
        Assert.Equal(42, (await pending).Value);
    }

    [Fact]
    public async Task RunFinallyAsync_Should_ShareTheReceiver_When_ACompiledBodyMutatesItAfterSuspending()
    {
        // arrange
        var holder = new ReceiverHolder();
        var gate = new TaskCompletionSource();

        // act
        var pending = StepRuntime.Default.RunFinallyAsync<MutableFinallySite, int>(new(holder, gate.Task), default);
        Assert.False(pending.IsCompleted);
        gate.SetResult();
        var result = await pending;

        // assert
        Assert.Equal(1, result.Value);
        Assert.Equal(2, holder.Receiver.Value);
    }

    private struct Receiver
    {
        public int Value;
    }

    private sealed class ReceiverHolder
    {
        public Receiver Receiver;
    }

    private readonly struct MutableFinallySite(ReceiverHolder holder, Task gate) : IAsyncFinallyOperations<int>
    {
        public (PlanNode? Cleanup, PlanNode? Owner) CleanupSite => default;

        public ValueTask<Result<int>> Body(StepContext context) => MutateAsync(holder, gate);

        public ValueTask<Result<Unit>> Cleanup(StepContext context)
        {
            Assert.Equal(1, holder.Receiver.Value);
            holder.Receiver.Value++;
            return new(Ok());
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async ValueTask<Result<int>> MutateAsync(ReceiverHolder holder, Task gate)
    {
        await gate;
        return Ok(++holder.Receiver.Value);
    }
}
