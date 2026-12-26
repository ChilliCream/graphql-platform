using System.Diagnostics;

namespace Foam;

// Wrappers may invoke this entry sequentially while their call is active.
[StackTraceHidden]
internal sealed class InvokedChild<TRoot, TResult>(PlanNode<TRoot, TResult> child, RootHolder<TRoot> root, Scope scope)
    : IUnobservedStep
    , IStep<TResult>
{
    private static readonly Plan<InvokedChild<TRoot, TResult>, TResult> s_plan = new(
        PlanNode.LeafAsync<InvokedChild<TRoot, TResult>, TResult>(
            static (ref step, context) => step.RunAsync(context),
            CallContract.Empty,
            []));

    IPlan<TResult> IStep<TResult>.Plan => s_plan;

    public ValueTask<Result<TResult>> RunAsync(StepContext context)
        => context.Runtime.WalkAsync(child, root, scope, context);
}
