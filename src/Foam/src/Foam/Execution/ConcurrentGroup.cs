using System.Runtime.ExceptionServices;

namespace Foam;

// What the operators that overlap work share: one linked token for all of it, and one outcome chosen after
// all of it has ended.
internal class ConcurrentGroup : IDisposable
{
    private readonly CancellationToken _caller;
    private readonly CancellationTokenSource? _source;

    public ConcurrentGroup(StepContext context)
    {
        _caller = context.CancellationToken;
        _caller.ThrowIfCancellationRequested();
        _source = context.IsCancellationDeferred ? null : CancellationTokenSource.CreateLinkedTokenSource(_caller);
        Context = context.WithResource(_source?.Token ?? CancellationToken.None);
    }

    // The context of every branch or item.
    public StepContext Context { get; }

    // An OperationCanceledException is the thrower's own exception only while this is false. Sample it when
    // the exception is observed: a ValueTask may deliver the continuation after completion.
    public bool IsCancellationRequested => Context.CancellationToken.IsCancellationRequested;

    // Cancels the others, unless cleanup defers cancellation. Cancel runs callbacks on the winning request;
    // the caller attributes the returned callback fault to whatever requested it.
    public Exception? Cancel()
    {
        try
        {
            _source?.Cancel();
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    // Call after everything has ended, with the first exception and failure in source order. Throws the
    // exception, else returns the failure, else throws if the caller canceled.
    public Failure? GetFailure(Exception? exception, Failure? failure)
    {
        if (exception is not null)
        {
            ExceptionDispatchInfo.Throw(exception);
        }

        if (failure is null)
        {
            _caller.ThrowIfCancellationRequested();
        }

        return failure;
    }

    public void Dispose() => _source?.Dispose();
}
