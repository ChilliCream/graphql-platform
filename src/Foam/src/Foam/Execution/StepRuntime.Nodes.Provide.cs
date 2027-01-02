using System.Diagnostics;

namespace Foam;

public sealed partial class StepRuntime
{
    internal ValueTask<Result<TResult>> ExecuteProvideAsync<TRoot, TResource, TResult>(
        ProvideNode<TRoot, TResource, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        where TResource : notnull
    {
        var operations = new AsyncNodeProvideOperations<TRoot, TResource, TResult>(node, root, scope);
        return node.OnCancellation is null
            ? KeepScopeAmbient(
                node,
                root,
                RunProvideAsync<AsyncNodeProvideOperations<TRoot, TResource, TResult>, TResource, TResult>(
                    operations,
                    context))
            : RunProvideWithCancellationAsync<
                AsyncNodeProvideOperations<TRoot, TResource, TResult>,
                TResource,
                TResult
            >(operations, context);
    }

    [StackTraceHidden]
    private readonly struct AsyncNodeProvideOperations<TRoot, TResource, TResult>(
        ProvideNode<TRoot, TResource, TResult> node,
        RootHolder<TRoot> root,
        Scope scope) : IAsyncProvideCancellationOperations<TResource, TResult> where TResource : notnull
    {
        public PlanNode ResourceSite => node;

        public ValueTask<Result<TResource>> Acquire(StepContext context)
            => context.Runtime.WalkPartAsync(node.Resource, root, scope, context);

        public ValueTask<Result<TResult>> Body(StepContext context)
            => context.Runtime.WalkPartAsync(node.Body, root, scope, context);

        public Failure OnCancellation() => node.OnCancellation!(ref root.Value, scope);
    }
}
