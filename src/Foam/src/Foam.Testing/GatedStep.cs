using System.Diagnostics;

namespace Foam.Testing;

internal readonly record struct GatedStep<TResult>(IStep<TResult> Step, StepGate Gate) : IUnobservedStep, IStep<TResult>
{
    private static readonly Plan<GatedStep<TResult>, TResult> s_plan = new(
        PlanNode.LeafAsync<GatedStep<TResult>, TResult>(
            static (ref step, context) => step.RunAsync(context),
            CallContract.Empty,
            []));

    IPlan<TResult> IStep<TResult>.Plan => s_plan;

    [StackTraceHidden]
    public async ValueTask<Result<TResult>> RunAsync(StepContext context)
    {
        await Gate.WaitAsync(context.CancellationToken).ConfigureAwait(false);
        return await context.InvokeAsync(Step).ConfigureAwait(false);
    }
}
