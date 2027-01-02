using System.Diagnostics;

namespace Foam;

public sealed partial class StepRuntime
{
    internal ValueTask<Result<TResult>> ExecuteFinallyAsync<TRoot, TResult>(
        FinallyNode<TRoot, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => KeepScopeAmbient(
            node,
            root,
            RunFinallyAsync<AsyncNodeFinallyOperations<TRoot, TResult>, TResult>(new(node, root, scope), context));

    internal ValueTask<Result<TResult>> ExecuteUsingAsync<TRoot, TResource, TResult>(
        UsingNode<TRoot, TResource, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => KeepScopeAmbient(
            node,
            root,
            RunUsingAsync<AsyncNodeUsingOperations<TRoot, TResource, TResult>, TResource, TResult>(
                new(node, root, scope),
                context));

    // The compiled method contains the statements of a scope whose steps are all synchronous. Any other scope is a
    // method of its own, and so is each of its parts that calls another step than a synchronous one.
    private static ValueTask<Result<TResult>> KeepScopeAmbient<TRoot, TResult>(
        PlanNode<TRoot, TResult> node,
        RootHolder<TRoot> root,
        ValueTask<Result<TResult>> pending)
        => node.IsSynchronous ? root.KeepAmbient(pending) : pending;

    private ValueTask<Result<TResult>> WalkPartAsync<TRoot, TResult>(
        PlanNode<TRoot, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => node.IsSynchronous ? WalkAsync(node, root, scope, context) : IsolatePart(node, root, scope, context);

    [StackTraceHidden]
    private static async ValueTask<Result<TResult>> IsolatePart<TRoot, TResult>(
        PlanNode<TRoot, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => await context.Runtime.WalkAsync(node, root, scope, context).ConfigureAwait(false);

    [StackTraceHidden]
    private readonly struct AsyncNodeFinallyOperations<TRoot, TResult>(
        FinallyNode<TRoot, TResult> node,
        RootHolder<TRoot> root,
        Scope scope) : IAsyncFinallyOperations<TResult>
    {
        public (PlanNode? Cleanup, PlanNode? Owner) CleanupSite => (node.Cleanup, node);

        public ValueTask<Result<TResult>> Body(StepContext context)
            => context.Runtime.WalkPartAsync(node.Body, root, scope, context);

        public ValueTask<Result<Unit>> Cleanup(StepContext context)
            => context.Runtime.WalkPartAsync(node.Cleanup, root, scope, context);
    }

    [StackTraceHidden]
    private readonly struct AsyncNodeUsingOperations<TRoot, TResource, TResult>(
        UsingNode<TRoot, TResource, TResult> node,
        RootHolder<TRoot> root,
        Scope scope) : IAsyncUsingOperations<TResource, TResult>
    {
        public (PlanNode? Cleanup, PlanNode? Owner) CleanupSite => (node.Release.Body, node);

        public ValueTask<Result<TResource>> Acquire(StepContext context)
            => context.Runtime.WalkPartAsync(node.Acquire, root, scope, context);

        public ValueTask<Result<TResult>> Body(TResource resource, StepContext context)
            => context.Runtime.WalkPartAsync(node.Body.Body, root, scope.Bind(node.Body.Parameter, resource), context);

        public ValueTask<Result<Unit>> Release(TResource resource, StepContext context)
            => context.Runtime.WalkPartAsync(
                node.Release.Body,
                root,
                scope.Bind(node.Release.Parameter, resource),
                context);
    }
}
