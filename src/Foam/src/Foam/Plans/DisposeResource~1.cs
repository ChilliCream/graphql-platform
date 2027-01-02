using System.Diagnostics;

namespace Foam;

internal sealed class DisposeResource<TResource>(TResource resource) : IUnobservedStep, IStep<Unit>
{
    private static readonly Plan<DisposeResource<TResource>, Unit> s_plan = new(
        PlanNode.LeafAsync<DisposeResource<TResource>, Unit>(
            static (ref step, context) => step.RunAsync(context),
            CallContract.Empty,
            []));

    IPlan<Unit> IStep<Unit>.Plan => s_plan;

    [StackTraceHidden]
    public async ValueTask<Result<Unit>> RunAsync(StepContext context)
    {
        if (resource is IAsyncDisposable asynchronous)
        {
            await asynchronous.DisposeAsync().ConfigureAwait(false);
        }
        else if (resource is IDisposable synchronous)
        {
            synchronous.Dispose();
        }
        return Flow.Ok();
    }
}
