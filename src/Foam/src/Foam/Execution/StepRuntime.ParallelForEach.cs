using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;

namespace Foam;

public sealed partial class StepRuntime
{
    internal ValueTask<Result<ImmutableArray<TResult>>> ExecuteParallelForEachAsync<TRoot, TItem, TResult>(
        ParallelForEachNode<TRoot, TItem, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
        => root.KeepAmbient(ParallelForEachNodeAsync(node, root, scope, context));

    private static async ValueTask<Result<ImmutableArray<TResult>>> ParallelForEachNodeAsync<TRoot, TItem, TResult>(
        ParallelForEachNode<TRoot, TItem, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
    {
        var source = await context.Runtime.WalkAsync(node.Source, root, scope, context).ConfigureAwait(false);
        if (!source.IsOk)
        {
            return source.Error;
        }

        var limit = await context
            .Runtime.WalkAsync(node.MaxDegreeOfParallelism, root, scope, context)
            .ConfigureAwait(false);
        if (!limit.IsOk)
        {
            return limit.Error;
        }

        return await context
            .Runtime.RunParallelForEachAsync<NodeParallelForEachOperations<TRoot, TItem, TResult>, TItem, TResult>(
                new(node, root.Value, scope),
                source.Value,
                limit.Value,
                node.CollectResults,
                context)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Runs the items of a compiled ParallelForEach site. A limit of -1 means
    /// <see cref="Environment.ProcessorCount"/>. Without collected results the value is an empty array.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [StackTraceHidden]
    public ValueTask<Result<ImmutableArray<TResult>>> RunParallelForEachAsync<TOperations, TItem, TResult>(
        TOperations operations,
        IEnumerable<TItem> source,
        int maxDegreeOfParallelism,
        bool collectResults,
        StepContext context)
        where TOperations : struct, IAsyncParallelForEachOperations<TItem, TResult>
        => ParallelForEachAsync<TOperations, TItem, TResult>(
            operations,
            source,
            maxDegreeOfParallelism,
            collectResults,
            context);

    // One coordinator: it alone reads the source and starts items, and it returns only after all of them ended.
    private static async ValueTask<Result<ImmutableArray<TResult>>> ParallelForEachAsync<TOperations, TItem, TResult>(
        TOperations operations,
        IEnumerable<TItem> source,
        int maxDegreeOfParallelism,
        bool collectResults,
        StepContext context)
        where TOperations : struct, IAsyncParallelForEachOperations<TItem, TResult>
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfZero(maxDegreeOfParallelism);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDegreeOfParallelism, -1);

        var limit = maxDegreeOfParallelism == -1 ? Environment.ProcessorCount : maxDegreeOfParallelism;
        using var group = new ParallelForEachGroup<TResult>(context, collectResults);
        using (var items = source.GetEnumerator())
        {
            long index = 0;
            try
            {
                while (true)
                {
                    await group.WaitForRunningAsync(limit - 1).ConfigureAwait(false);
                    if (!group.CanStart() || !items.MoveNext())
                    {
                        break;
                    }

                    var item = items.Current;
                    // An item may have stopped the group while the source produced this one.
                    if (!group.CanStart())
                    {
                        break;
                    }

                    group.Start(operations, item, index++);
                }
            }
            catch (OperationCanceledException) when (group.IsCancellationRequested) { }
            catch (Exception exception)
            {
                // The source failed: this is the exception of the item it could not deliver.
                group.Stop(index, exception);
            }

            // Items may read data that the enumerator owns, so it is disposed after the last one ended.
            await group.WaitForRunningAsync(0).ConfigureAwait(false);
        }

        if (group.GetFailure(group.Exception, group.Failure) is { } failure)
        {
            return failure;
        }

        return Flow.Ok(group.GetResults());
    }

    // The running count, what stopped the loop, the results and the waiter are guarded by the lock on the group.
    private sealed class ParallelForEachGroup<TResult>(StepContext context, bool collectResults)
        : ConcurrentGroup(context)
    {
        private readonly ImmutableArray<TResult>.Builder? _results = collectResults
            ? ImmutableArray.CreateBuilder<TResult>()
            : null;
        private TaskCompletionSource? _waiter;
        private int _running;
        private int _wakeAt;
        private long _exceptionIndex;
        private long _failureIndex;

        // The exception and the failure of the first item in source order that has one. Read them once no item runs.
        public Exception? Exception { get; private set; }

        public Failure? Failure { get; private set; }

        public bool CanStart()
        {
            lock (this)
            {
                return Exception is null && Failure is null && !IsCancellationRequested;
            }
        }

        public void Start<TOperations, TItem>(TOperations operations, TItem item, long index)
            where TOperations : struct, IAsyncParallelForEachOperations<TItem, TResult>
        {
            lock (this)
            {
                // The slot first: if adding it throws, no item counts as running.
                _results?.Add(default!);
                _running++;
            }

            // The task is not needed: it catches everything, and the running count tracks its end.
            _ = ObserveAsync(operations, item, index);
        }

        // The index is the position of the item in source order.
        public void Stop(long index, Exception exception)
        {
            Record(index, exception);
            CancelFor(index);
        }

        // Completes when at most the given number of items run. Only the coordinator waits.
        public Task WaitForRunningAsync(int count)
        {
            lock (this)
            {
                if (_running <= count)
                {
                    return Task.CompletedTask;
                }

                _wakeAt = count;
                _waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
                return _waiter.Task;
            }
        }

        public ImmutableArray<TResult> GetResults()
            => _results is null ? []
            : _results.Count == _results.Capacity ? _results.MoveToImmutable() : _results.ToImmutable();

        private async Task ObserveAsync<TOperations, TItem>(TOperations operations, TItem item, long index)
            where TOperations : struct, IAsyncParallelForEachOperations<TItem, TResult>
        {
            // The async boundary restores ambient state after starting each item on this thread.
            try
            {
                var result = await operations.Body(item, Context).ConfigureAwait(false);
                if (!result.IsOk)
                {
                    Stop(index, result.Error);
                }
                else if (_results is not null)
                {
                    lock (this)
                    {
                        _results[(int)index] = result.Value;
                    }
                }
            }
            catch (OperationCanceledException) when (IsCancellationRequested) { }
            catch (Exception exception)
            {
                Stop(index, exception);
            }

            // Last: the group, and with it the token source, may be disposed once no item runs.
            Exit();
        }

        private void Stop(long index, Failure failure)
        {
            lock (this)
            {
                if (Failure is null || index < _failureIndex)
                {
                    Failure = failure;
                    _failureIndex = index;
                }
            }

            CancelFor(index);
        }

        private void Record(long index, Exception exception)
        {
            lock (this)
            {
                if (Exception is null || index < _exceptionIndex)
                {
                    Exception = exception;
                    _exceptionIndex = index;
                }
            }
        }

        // Never under the lock: cancellation runs callbacks inline.
        private void CancelFor(long index)
        {
            if (Cancel() is { } callbackFault)
            {
                Record(index, callbackFault);
            }
        }

        private void Exit()
        {
            TaskCompletionSource? waiter = null;
            lock (this)
            {
                if (--_running <= _wakeAt)
                {
                    (waiter, _waiter) = (_waiter, null);
                }
            }

            waiter?.SetResult();
        }
    }

    private readonly struct NodeParallelForEachOperations<TRoot, TItem, TResult>(
        ParallelForEachNode<TRoot, TItem, TResult> node,
        TRoot root,
        Scope scope) : IAsyncParallelForEachOperations<TItem, TResult>
    {
        public ValueTask<Result<TResult>> Body(TItem item, StepContext context)
            => context.Runtime.ExecuteLambdaAsync(node.Body, item, new(root), scope, context);
    }
}
