namespace Foam;

public sealed partial class StepRuntime
{
    // A call that a walk or the executor makes. CallAsync and InvokeAsync do the same without this method in between.
    private static ValueTask<Result<T>> HandleAsync<T, TStep>(
        StepHandlers handlers,
        in StepCall<T, TStep> call,
        Type? caller,
        int number,
        SourceLocation? location,
        bool runsOriginal = false)
        where TStep : IStep<T>
        => handlers.Find<T, TStep>(call.Step, caller, number, location, runsOriginal) is { } handler
            ? handler(call)
            : call.RunAsync();

    // The caller has admitted the step: nothing here checks for cancellation before the listener starts.
    // Not an async method: that would restore the ambient context of the caller and drop what a step that
    // completes here has written to it.
    internal static ValueTask<Result<T>> ObserveAsync<T, TStep>(
        StepListener listener,
        StepInfo step,
        StepHandler<T, TStep> inner,
        in StepCall<T, TStep> call)
        where TStep : IStep<T>
    {
        try
        {
            // Null while the application suppresses the flow: there is then no context to restore by hand.
            var ambient = ExecutionContext.Capture();
            if (ambient is null)
            {
                return ObserveRestoringAsync(listener, step, inner, call);
            }

            var activity = Start<T, TStep>(listener, step, call.Step);
            var pending = StartObserved(inner, call);
            if (pending.IsCompleted)
            {
                return new(EndObservation(listener, step, activity, pending, call.Context.CancellationToken));
            }

            var observed = ObservePendingAsync(listener, step, activity, pending, call.Context.CancellationToken);

            // The rest of the observation has kept the listener's context. The caller gets back its own.
            ExecutionContext.Restore(ambient);
            return observed;
        }
        catch (Exception exception)
        {
            return Faulted<T>(exception);
        }
    }

    // An async method gives its caller back the context it had, also while the flow is suppressed.
    private static async ValueTask<Result<T>> ObserveRestoringAsync<T, TStep>(
        StepListener listener,
        StepInfo step,
        StepHandler<T, TStep> inner,
        StepCall<T, TStep> call)
        where TStep : IStep<T>
    {
        var activity = Start<T, TStep>(listener, step, call.Step);
        var pending = StartObserved(inner, call);
        return await ObservePendingAsync(listener, step, activity, pending, call.Context.CancellationToken)
            .ConfigureAwait(false);
    }

    private static IDisposable Start<T, TStep>(StepListener listener, StepInfo step, TStep called)
        where TStep : IStep<T>
    {
        // Only a recorder pays for boxing the step.
        if (listener is IStepRecorder recorder)
        {
            recorder.Record(called);
        }

        return listener.Execute(step);
    }

    // What the step throws right away is reported like what its task holds.
    private static ValueTask<Result<T>> StartObserved<T, TStep>(StepHandler<T, TStep> inner, in StepCall<T, TStep> call)
        where TStep : IStep<T>
    {
        try
        {
            return inner(call);
        }
        catch (Exception exception)
        {
            return Faulted<T>(exception);
        }
    }

    private static Result<T> EndObservation<T>(
        StepListener listener,
        StepInfo step,
        IDisposable activity,
        ValueTask<Result<T>> completed,
        CancellationToken cancellationToken)
    {
        using (activity)
        {
            Result<T> result;
            try
            {
                result = completed.GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                ReportException(listener, step, activity, exception, cancellationToken);
                throw;
            }

            if (!result.IsOk)
            {
                ReportError(listener, step, activity, result.Error);
            }

            return result;
        }
    }

    private static async ValueTask<Result<T>> ObservePendingAsync<T>(
        StepListener listener,
        StepInfo step,
        IDisposable activity,
        ValueTask<Result<T>> pending,
        CancellationToken cancellationToken)
    {
        using (activity)
        {
            Result<T> result;
            try
            {
                result = await pending.ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                ReportException(listener, step, activity, exception, cancellationToken);
                throw;
            }

            if (!result.IsOk)
            {
                ReportError(listener, step, activity, result.Error);
            }

            return result;
        }
    }

    private static void ReportError(StepListener listener, StepInfo step, IDisposable activity, Failure failure)
    {
        if (activity is StepMeasurement measurement)
        {
            measurement.ErrorType = failure.Type;
        }

        listener.StepError(step, failure);
    }

    private static void ReportException(
        StepListener listener,
        StepInfo step,
        IDisposable activity,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is OperationCanceledException
            && cancellationToken.IsCancellationRequested)
        {
            listener.StepCanceled(step);
        }
        else
        {
            if (activity is StepMeasurement measurement)
            {
                measurement.ErrorType = exception.GetType();
            }

            listener.StepError(step, exception);
        }
    }
}
