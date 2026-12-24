using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Foam;

public sealed partial class StepRuntime
{
    // A walked call of a runtime with listeners, which the walk admitted. A call with a known step type was decided
    // at its call site, where its observation is already part of the prepared plan of the caller. Only the run shows
    // any other step, so it is decided as it arrives.
    internal ValueTask<Result<T>> ExecuteCalledAsync<TRoot, TStep, T>(
        CallNode<TRoot, TStep, T> node,
        TStep step,
        StepContext context)
        where TStep : IStep<T>
    {
        var plan = step.Plan;

        return TryExecutePreparedAsync<T, TStep>(
            plan,
            step,
            context,
            admitted: true,
            isEntry: node.KnownStepType is null,
            node.RunLocation,
            out var prepared)
            ? prepared
            : ExecutePlanAsync<T, TStep>(plan, step, context, admitted: true, node.IsSynchronous);
    }

    // Not inlined: the prepared path must not grow the frame of a runtime without listeners.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private ValueTask<Result<T>> ExecuteEntryAsync<T, TStep>(
        IPlan<T> plan,
        TStep step,
        StepContext context,
        bool admitted)
        where TStep : IStep<T>
        => TryExecutePreparedAsync<T, TStep>(
            plan,
            step,
            context,
            admitted,
            isEntry: true,
            location: null,
            out var prepared)
            ? prepared
            : ExecutePlanAsync<T, TStep>(plan, step, context, admitted);

    // Runs a step on the plan prepared for the listeners. False means that the step runs as it does without
    // them.
    private bool TryExecutePreparedAsync<T, TStep>(
        IPlan<T> plan,
        TStep step,
        StepContext context,
        bool admitted,
        bool isEntry,
        SourceLocation? location,
        out ValueTask<Result<T>> result)
        where TStep : IStep<T>
    {
        try
        {
            // The typed root keeps a struct step unboxed.
            if (plan is Plan<TStep, T> typed)
            {
                return TryExecutePreparedAsync(
                    typed.Root,
                    step,
                    context,
                    admitted,
                    isEntry,
                    location,
                    typed.IsRunByStepEntry,
                    out result);
            }

            if (plan is IExecutablePlan<T> executable)
            {
                return executable.TryExecutePreparedAsync(step, context, admitted, isEntry, location, out result);
            }

            // A plan that is not Foam's runs itself, so the step is observed around it.
            var entry = StepEntryNode<TStep, T>.Instance;
            if (isEntry
                && _preparation!.GetEntry(entry, GetStepType<T, TStep>(step), location, isSynchronous: false, entry)
                    is { } observed)
            {
                result = ObserveAsync(observed, new RootHolder<TStep>(step), default, context);
                return true;
            }
        }
        catch (Exception exception)
        {
            // Preparation calls CanHandle. What it throws is reported through the task, as the step's own is.
            result = Faulted<T>(exception);
            return true;
        }

        result = default;
        return false;
    }

    internal bool TryExecutePreparedAsync<TRoot, T>(
        PlanNode<TRoot, T> root,
        TRoot step,
        StepContext context,
        bool admitted,
        bool isEntry,
        SourceLocation? location,
        bool isRunByStepEntry,
        out ValueTask<Result<T>> result)
        where TRoot : IStep<T>
    {
        if (isEntry
            && _preparation!.GetEntry(
                root,
                GetStepType<T, TRoot>(step),
                location,
                root.IsSynchronous,
                isRunByStepEntry ? StepEntryNode<TRoot, T>.Instance : null)
                is { } observed)
        {
            result = ObserveAsync(observed, new RootHolder<TRoot>(step), default, context);
            return true;
        }

        var body = _preparation!.GetBody(root);
        if (ReferenceEquals(body, root))
        {
            result = default;
            return false;
        }

        result = ExecuteAsync(body, step, context, admitted);
        return true;
    }

    private static Type GetStepType<T, TStep>(TStep step)
        where TStep : IStep<T>
        => typeof(TStep).IsValueType ? typeof(TStep) : step.GetType();

    // The caller has admitted the step: nothing here checks for cancellation before the listener starts.
    // Not an async method: that would restore the ambient context of the caller and drop what a step that
    // completes here has written to it.
    internal static ValueTask<Result<TResult>> ObserveAsync<TRoot, TResult>(
        ObserveNode<TRoot, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
    {
        try
        {
            // Null while the application suppresses the flow: there is then no context to restore by hand.
            var ambient = ExecutionContext.Capture();
            if (ambient is null)
            {
                return ObserveRestoringAsync(node, root, scope, context);
            }

            var activity = node.Listener.Execute(node.Step);
            var pending = StartObserved(node, root, scope, context);
            if (pending.IsCompleted)
            {
                return new(EndObservation(node, activity, pending, context));
            }

            var observed = ObservePendingAsync(node, activity, pending, context);

            // The rest of the observation has kept the listener's context. The caller gets back its own.
            ExecutionContext.Restore(ambient);
            return observed;
        }
        catch (Exception exception)
        {
            return Faulted<TResult>(exception);
        }
    }

    // An async method gives its caller back the context it had, also while the flow is suppressed.
    private static async ValueTask<Result<TResult>> ObserveRestoringAsync<TRoot, TResult>(
        ObserveNode<TRoot, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
    {
        var activity = node.Listener.Execute(node.Step);
        var pending = StartObserved(node, root, scope, context);
        return await ObservePendingAsync(node, activity, pending, context).ConfigureAwait(false);
    }

    // What the step throws right away is reported like what its task holds.
    private static ValueTask<Result<TResult>> StartObserved<TRoot, TResult>(
        ObserveNode<TRoot, TResult> node,
        RootHolder<TRoot> root,
        Scope scope,
        StepContext context)
    {
        try
        {
            return node.RunsPlan
                ? context.Runtime.ExecuteNodeAsync(node.Source, root.Value, scope, context, admitted: true)
                : node.Source.DispatchAsync(root, scope, context);
        }
        catch (Exception exception)
        {
            return Faulted<TResult>(exception);
        }
    }

    private static Result<TResult> EndObservation<TRoot, TResult>(
        ObserveNode<TRoot, TResult> node,
        IDisposable activity,
        ValueTask<Result<TResult>> completed,
        StepContext context)
    {
        using (activity)
        {
            Result<TResult> result;
            try
            {
                result = completed.GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                ReportException(node, exception, context);
                throw;
            }

            if (!result.IsOk)
            {
                node.Listener.StepError(node.Step, result.Error);
            }

            return result;
        }
    }

    private static async ValueTask<Result<TResult>> ObservePendingAsync<TRoot, TResult>(
        ObserveNode<TRoot, TResult> node,
        IDisposable activity,
        ValueTask<Result<TResult>> pending,
        StepContext context)
    {
        using (activity)
        {
            Result<TResult> result;
            try
            {
                result = await pending.ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                ReportException(node, exception, context);
                throw;
            }

            if (!result.IsOk)
            {
                node.Listener.StepError(node.Step, result.Error);
            }

            return result;
        }
    }

    private static void ReportException<TRoot, TResult>(
        ObserveNode<TRoot, TResult> node,
        Exception exception,
        StepContext context)
    {
        if (exception is OperationCanceledException
            && context.CancellationToken.IsCancellationRequested)
        {
            node.Listener.StepCanceled(node.Step);
        }
        else
        {
            node.Listener.StepError(node.Step, exception);
        }
    }
}
