using System.Diagnostics.CodeAnalysis;
using Foam.Tests.FixedExecution;
using static Foam.Flow;
using static Foam.Tests.Steps;

namespace Foam.Tests;

public sealed class CompiledEntryBehaviorTests
{
    [Fact]
    public async Task RunAsync_Should_FollowCSharpAmbientFlow_When_TheCompositionSuspends()
    {
        // arrange
        var generated = new ExecutionProbe(suspend: true);
        var handwritten = new ExecutionProbe(suspend: true);

        // act
        var compiled = new FixedFluent(generated).RunAsync(default);
        var control = RunHandwritten(handwritten);
        generated.Resume();
        handwritten.Resume();
        var result = await compiled;
        var expected = await control;

        // assert
        Assert.Equal(expected.Value, result.Value);
        Assert.Equal(handwritten.Events, generated.Events);
        Assert.Equal(0, generated.Ambient.Value);

        static async ValueTask<Result<int>> RunHandwritten(ExecutionProbe probe)
        {
            var source = await new FixedSeed(probe).RunAsync(default);
            var check = await new FixedCheck(source.Value, probe).RunAsync(default);
            Assert.True(check.IsOk);
            return await new FixedFinish(source.Value, probe).RunAsync(default);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_SkipConstruction_When_CanceledDuringASource(bool compiled)
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        var context = StepRuntime.Default.CreateContext(cancellationToken: cancellation.Token);
        var probe = new ExecutionProbe(suspend: true);
        var plan = compiled ? FixedFluent.Plan : FixedFluent.Plan.RewriteWithoutCompiledMethods();

        // act
        var pending = context.Runtime.RunAsync(plan, new FixedFluent(probe), context).AsTask();
        cancellation.Cancel();
        probe.Resume();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        // assert
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(["build seed:0", "seed:0", "build check:7", "check:7"], probe.Events);
    }

    [Fact]
    public async Task RunAsync_Should_CancelOnlyTheAsyncEntry_When_TheLeafTaskFaultsWithCancellation()
    {
        // arrange
        var error = new OperationCanceledException(new CancellationToken(canceled: true));
        var step = new GeneratedFaultedLeaf(error);

        // act
        var direct = step.RunAsync(default).AsTask();
        var walked = StepRuntime.Default.RunAsync(GeneratedFaultedLeaf.Plan, step, default).AsTask();
        Assert.Same(error, await Assert.ThrowsAnyAsync<OperationCanceledException>(() => direct));
        Assert.Same(error, await Assert.ThrowsAnyAsync<OperationCanceledException>(() => walked));

        // assert
        Assert.True(direct.IsCanceled);
        Assert.True(walked.IsFaulted);
    }

    [Theory]
    [InlineData("direct")]
    [InlineData("source")]
    [InlineData("continuation")]
    [InlineData("map")]
    public async Task RunAsync_Should_CancelInBothForms_When_ACompositionAwaitsALeafFault(string placement)
    {
        // arrange
        var error = new OperationCanceledException(new CancellationToken(canceled: true));

        // act
        var forms = placement switch
        {
            "direct" => Run(GeneratedFaultedDirect.Plan, new GeneratedFaultedDirect(error)),
            "source" => Run(GeneratedFaultedSource.Plan, new GeneratedFaultedSource(error)),
            "continuation" => Run(GeneratedFaultedContinuation.Plan, new GeneratedFaultedContinuation(error)),
            _ => Run(GeneratedFaultedMap.Plan, new GeneratedFaultedMap(error))
        };
        Assert.Same(error, await Assert.ThrowsAnyAsync<OperationCanceledException>(() => forms.Compiled));
        Assert.Same(error, await Assert.ThrowsAnyAsync<OperationCanceledException>(() => forms.Walked));

        // assert
        Assert.True(forms.Compiled.IsCanceled);
        Assert.True(forms.Walked.IsCanceled);

        static (Task<Result<int>> Compiled, Task<Result<int>> Walked) Run<T>(Plan<T, int> plan, T step)
            where T : IStep<int>
        {
            Assert.True(plan.Root.HasCompiledMethod);
            return (
                StepRuntime.Default.RunAsync(plan, step, default).AsTask(),
                StepRuntime.Default.RunAsync(plan.RewriteWithoutCompiledMethods(), step, default).AsTask());
        }
    }
}

[Step]
internal sealed partial record GeneratedFaultedLeaf(OperationCanceledException Error)
{
    [SuppressMessage(
        "Foam",
        "FOAM301",
        Justification = "A faulted task, not an authored Foam outcome, is the test input.")]
    private ValueTask<Result<int>> Execute() => ValueTask.FromException<Result<int>>(Error);
}

[Step]
internal sealed partial record GeneratedFaultedDirect(OperationCanceledException Error)
{
    private IStep<int> Execute() => GeneratedFaultedLeaf(Error);
}

[Step]
internal sealed partial record GeneratedFaultedSource(OperationCanceledException Error)
{
    private IStep<int> Execute() => GeneratedFaultedLeaf(Error).Then(value => Ok(value));
}

[Step]
internal sealed partial record GeneratedFaultedContinuation(OperationCanceledException Error)
{
    private IStep<int> Execute() => Ok(1).Then(_ => GeneratedFaultedLeaf(Error));
}

[Step]
internal sealed partial record GeneratedFaultedMap(OperationCanceledException Error)
{
    private IStep<int> Execute() => GeneratedFaultedLeaf(Error).Map(value => value + 1);
}
