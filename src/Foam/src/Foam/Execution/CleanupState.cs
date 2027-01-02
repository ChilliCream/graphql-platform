using System.ComponentModel;

namespace Foam;

/// <summary>
/// The outcome of the body of a Using or Finally, which decides the exception of a cleanup that fails.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public struct CleanupState
{
    private Failure? _failure;
    private Exception? _exception;

    /// <summary>
    /// Records that the body ended with a failure, and returns it.
    /// </summary>
    public Failure Observe(Failure failure)
    {
        _failure = failure;
        return failure;
    }

    /// <summary>
    /// Records that the body threw. An inner cleanup may have replaced a failure that was recorded before.
    /// </summary>
    public void Observe(Exception exception)
    {
        _failure = null;
        _exception = exception;
    }

    /// <summary>
    /// Throws the exception that replaces the one a cleanup threw. Returns when the original exception stays.
    /// </summary>
    /// <exception cref="CleanupException">The body did not succeed either, or the cleanup was canceled.</exception>
    public readonly void HandleException(Exception error, PlanNode? cleanup, PlanNode? owner)
    {
        if (HasBodyFault)
        {
            throw ThrowHelper.CleanupAfterBodyFault(error, _exception, _failure, cleanup, owner);
        }

        if (error is OperationCanceledException)
        {
            throw ThrowHelper.CleanupCanceled(error, cleanup, owner);
        }
    }

    /// <summary>
    /// Creates the exception of a cleanup that returned a failure.
    /// </summary>
    public static Exception InvalidCleanup(Failure failure, PlanNode? cleanup, PlanNode? owner)
        => ThrowHelper.InvalidCleanup(failure, cleanup, owner);

    internal Result<TResult> Observe<TResult>(Result<TResult> result)
    {
        if (!result.IsOk)
        {
            _failure = result.Error;
        }

        return result;
    }

    internal readonly Exception ReleaseFailure(Exception error, PlanNode? release, PlanNode? owner)
        => HasBodyFault ? ThrowHelper.CleanupAfterBodyFault(error, _exception, _failure, release, owner) : error;

    private readonly bool HasBodyFault => _exception is not null || _failure is not null;
}
