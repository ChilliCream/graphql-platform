using System.ComponentModel;
using System.Diagnostics;

namespace Foam;

public sealed partial class StepRuntime
{
    internal ValueTask<Result<(TFirst, TSecond)>> ExecuteWhenAllAsync<TRoot, TFirst, TSecond>(
        WhenAllNode<TRoot, TFirst, TSecond> node,
        TRoot root,
        Scope scope,
        StepContext context)
        => RunWhenAllAsync<NodeWhenAllOperations<TRoot, TFirst, TSecond>, TFirst, TSecond>(
            new(node, root, scope),
            context);

    internal ValueTask<Result<(TFirst, TSecond, TThird)>> ExecuteWhenAllAsync<TRoot, TFirst, TSecond, TThird>(
        WhenAllNode<TRoot, TFirst, TSecond, TThird> node,
        TRoot root,
        Scope scope,
        StepContext context)
        => RunWhenAllAsync<NodeWhenAllOperations<TRoot, TFirst, TSecond, TThird>, TFirst, TSecond, TThird>(
            new(node, root, scope),
            context);

    internal ValueTask<Result<(TFirst, TSecond, TThird, TFourth)>> ExecuteWhenAllAsync<
        TRoot,
        TFirst,
        TSecond,
        TThird,
        TFourth>(
        WhenAllNode<TRoot, TFirst, TSecond, TThird, TFourth> node,
        TRoot root,
        Scope scope,
        StepContext context)
        => RunWhenAllAsync<
            NodeWhenAllOperations<TRoot, TFirst, TSecond, TThird, TFourth>,
            TFirst,
            TSecond,
            TThird,
            TFourth
        >(new(node, root, scope), context);

    /// <summary>Runs the branches of a compiled 2-branch WhenAll site.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [StackTraceHidden]
    public ValueTask<Result<(TFirst, TSecond)>> RunWhenAllAsync<TOperations, TFirst, TSecond>(
        TOperations operations,
        StepContext context)
        where TOperations : struct, IAsyncWhenAllOperations<TFirst, TSecond>
        => WhenAllAsync<TOperations, TFirst, TSecond>(operations, context);

    private static async ValueTask<Result<(TFirst, TSecond)>> WhenAllAsync<TOperations, TFirst, TSecond>(
        TOperations operations,
        StepContext context)
        where TOperations : struct, IAsyncWhenAllOperations<TFirst, TSecond>
    {
        using var group = new WhenAllGroup(context);
        var first = group.Start(operations, static (site, ctx) => site.First(ctx));
        var second = group.Start(operations, static (site, ctx) => site.Second(ctx));

        var f = await first.ConfigureAwait(false);
        var s = await second.ConfigureAwait(false);
        if (group.GetFailure(f.Fault ?? s.Fault, f.Failure ?? s.Failure) is { } failure)
        {
            return failure;
        }

        return Flow.Ok((f.Value, s.Value));
    }

    /// <summary>Runs the branches of a compiled 3-branch WhenAll site.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [StackTraceHidden]
    public ValueTask<Result<(TFirst, TSecond, TThird)>> RunWhenAllAsync<TOperations, TFirst, TSecond, TThird>(
        TOperations operations,
        StepContext context)
        where TOperations : struct, IAsyncWhenAllOperations<TFirst, TSecond, TThird>
        => WhenAllAsync<TOperations, TFirst, TSecond, TThird>(operations, context);

    private static async ValueTask<Result<(TFirst, TSecond, TThird)>> WhenAllAsync<
        TOperations,
        TFirst,
        TSecond,
        TThird>(TOperations operations, StepContext context)
        where TOperations : struct, IAsyncWhenAllOperations<TFirst, TSecond, TThird>
    {
        using var group = new WhenAllGroup(context);
        var first = group.Start(operations, static (site, ctx) => site.First(ctx));
        var second = group.Start(operations, static (site, ctx) => site.Second(ctx));
        var third = group.Start(operations, static (site, ctx) => site.Third(ctx));

        var f = await first.ConfigureAwait(false);
        var s = await second.ConfigureAwait(false);
        var t = await third.ConfigureAwait(false);
        if (group.GetFailure(f.Fault ?? s.Fault ?? t.Fault, f.Failure ?? s.Failure ?? t.Failure) is { } failure)
        {
            return failure;
        }

        return Flow.Ok((f.Value, s.Value, t.Value));
    }

    /// <summary>Runs the branches of a compiled 4-branch WhenAll site.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [StackTraceHidden]
    public ValueTask<Result<(TFirst, TSecond, TThird, TFourth)>> RunWhenAllAsync<
        TOperations,
        TFirst,
        TSecond,
        TThird,
        TFourth>(TOperations operations, StepContext context)
        where TOperations : struct, IAsyncWhenAllOperations<TFirst, TSecond, TThird, TFourth>
        => WhenAllAsync<TOperations, TFirst, TSecond, TThird, TFourth>(operations, context);

    private static async ValueTask<Result<(TFirst, TSecond, TThird, TFourth)>> WhenAllAsync<
        TOperations,
        TFirst,
        TSecond,
        TThird,
        TFourth>(TOperations operations, StepContext context)
        where TOperations : struct, IAsyncWhenAllOperations<TFirst, TSecond, TThird, TFourth>
    {
        using var group = new WhenAllGroup(context);
        var first = group.Start(operations, static (site, ctx) => site.First(ctx));
        var second = group.Start(operations, static (site, ctx) => site.Second(ctx));
        var third = group.Start(operations, static (site, ctx) => site.Third(ctx));
        var fourth = group.Start(operations, static (site, ctx) => site.Fourth(ctx));

        var f = await first.ConfigureAwait(false);
        var s = await second.ConfigureAwait(false);
        var t = await third.ConfigureAwait(false);
        var fourthOutcome = await fourth.ConfigureAwait(false);
        if (group.GetFailure(
                f.Fault ?? s.Fault ?? t.Fault ?? fourthOutcome.Fault,
                f.Failure ?? s.Failure ?? t.Failure ?? fourthOutcome.Failure) is
            { } failure)
        {
            return failure;
        }

        return Flow.Ok((f.Value, s.Value, t.Value, fourthOutcome.Value));
    }

    private sealed class WhenAllGroup(StepContext context) : ConcurrentGroup(context)
    {
        private bool _stopStarting;

        public ValueTask<BranchOutcome<T>> Start<TOperations, T>(
            TOperations operations,
            Func<TOperations, StepContext, ValueTask<Result<T>>> branch)
        {
            if (_stopStarting || IsCancellationRequested)
            {
                return default;
            }

            var pending = ObserveAsync(operations, branch);
            if (!pending.IsCompletedSuccessfully)
            {
                return pending;
            }

            var outcome = pending.Result;
            // Inline failure stops admission even when cleanup defers cancellation.
            _stopStarting = !outcome.Succeeded;
            return new(outcome);
        }

        private async ValueTask<BranchOutcome<T>> ObserveAsync<TOperations, T>(
            TOperations operations,
            Func<TOperations, StepContext, ValueTask<Result<T>>> branch)
        {
            // The async boundary restores ambient state after starting each branch on this thread.
            Failure? failure = null;
            Exception? fault = null;
            try
            {
                var result = await branch(operations, Context).ConfigureAwait(false);
                if (result.IsOk)
                {
                    return new(result.Value, true, null, null);
                }

                failure = result.Error;
            }
            catch (OperationCanceledException) when (IsCancellationRequested)
            {
                return default;
            }
            catch (Exception exception)
            {
                fault = exception;
            }

            // Not 'fault ??= Cancel()': a branch that threw must cancel the others too.
            var callbackFault = Cancel();
            fault ??= callbackFault;

            return new(default!, false, failure, fault);
        }
    }

    private readonly record struct BranchOutcome<T>(T Value, bool Succeeded, Failure? Failure, Exception? Fault);

    private readonly struct NodeWhenAllOperations<TRoot, TFirst, TSecond>(
        WhenAllNode<TRoot, TFirst, TSecond> node,
        TRoot root,
        Scope scope) : IAsyncWhenAllOperations<TFirst, TSecond>
    {
        public ValueTask<Result<TFirst>> First(StepContext context)
            => context.Runtime.WalkAsync(node.First, new(root), scope, context);

        public ValueTask<Result<TSecond>> Second(StepContext context)
            => context.Runtime.WalkAsync(node.Second, new(root), scope, context);
    }

    private readonly struct NodeWhenAllOperations<TRoot, TFirst, TSecond, TThird>(
        WhenAllNode<TRoot, TFirst, TSecond, TThird> node,
        TRoot root,
        Scope scope) : IAsyncWhenAllOperations<TFirst, TSecond, TThird>
    {
        public ValueTask<Result<TFirst>> First(StepContext context)
            => context.Runtime.WalkAsync(node.First, new(root), scope, context);

        public ValueTask<Result<TSecond>> Second(StepContext context)
            => context.Runtime.WalkAsync(node.Second, new(root), scope, context);

        public ValueTask<Result<TThird>> Third(StepContext context)
            => context.Runtime.WalkAsync(node.Third, new(root), scope, context);
    }

    private readonly struct NodeWhenAllOperations<TRoot, TFirst, TSecond, TThird, TFourth>(
        WhenAllNode<TRoot, TFirst, TSecond, TThird, TFourth> node,
        TRoot root,
        Scope scope) : IAsyncWhenAllOperations<TFirst, TSecond, TThird, TFourth>
    {
        public ValueTask<Result<TFirst>> First(StepContext context)
            => context.Runtime.WalkAsync(node.First, new(root), scope, context);

        public ValueTask<Result<TSecond>> Second(StepContext context)
            => context.Runtime.WalkAsync(node.Second, new(root), scope, context);

        public ValueTask<Result<TThird>> Third(StepContext context)
            => context.Runtime.WalkAsync(node.Third, new(root), scope, context);

        public ValueTask<Result<TFourth>> Fourth(StepContext context)
            => context.Runtime.WalkAsync(node.Fourth, new(root), scope, context);
    }
}
