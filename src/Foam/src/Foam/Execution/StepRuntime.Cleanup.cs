using System.ComponentModel;
using System.Diagnostics;

namespace Foam;

public sealed partial class StepRuntime
{
    /// <summary>
    /// Runs an asynchronous body and always runs cleanup with cancellation deferred.
    /// </summary>
    /// <typeparam name="TOperations">The operations struct.</typeparam>
    /// <typeparam name="TResult">The body result type.</typeparam>
    /// <param name="operations">A copy of the operations. Store state shared with the caller behind a reference.</param>
    /// <param name="context">The context for the body.</param>
    /// <exception cref="InvalidOperationException">Cleanup returned a declared failure after the body succeeded.</exception>
    /// <exception cref="CleanupException">Cleanup threw a cancellation after the body succeeded, or both the body and cleanup failed.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ValueTask<Result<TResult>> RunFinallyAsync<TOperations, TResult>(TOperations operations, StepContext context)
        where TOperations : struct, IAsyncFinallyOperations<TResult>
        => RunUsingAsync<AsyncFinallyAdapter<TOperations, TResult>, Unit, TResult>(new(operations), context);

    [StackTraceHidden]
    private struct AsyncFinallyAdapter<TOperations, TResult>(TOperations operations)
        : IAsyncUsingOperations<Unit, TResult> where TOperations : struct, IAsyncFinallyOperations<TResult>
    {
        public readonly (PlanNode? Cleanup, PlanNode? Owner) CleanupSite => operations.CleanupSite;

        public readonly ValueTask<Result<Unit>> Acquire(StepContext context) => new(Flow.Ok());

        public ValueTask<Result<TResult>> Body(Unit resource, StepContext context) => operations.Body(context);

        public ValueTask<Result<Unit>> Release(Unit resource, StepContext context) => operations.Cleanup(context);
    }

    /// <summary>
    /// Acquires a resource, runs an asynchronous body and releases the resource with cancellation deferred.
    /// </summary>
    /// <typeparam name="TOperations">The operations struct.</typeparam>
    /// <typeparam name="TResource">The resource type.</typeparam>
    /// <typeparam name="TResult">The body result type.</typeparam>
    /// <param name="operations">A copy of the operations. Store state shared with the caller behind a reference.</param>
    /// <param name="context">The context for acquisition and the body.</param>
    /// <exception cref="InvalidOperationException">Release returned a declared failure after the body succeeded.</exception>
    /// <exception cref="CleanupException">Release threw a cancellation after the body succeeded, or both the body and release failed.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ValueTask<Result<TResult>> RunUsingAsync<TOperations, TResource, TResult>(
        TOperations operations,
        StepContext context)
        where TOperations : struct, IAsyncUsingOperations<TResource, TResult>
        => UsingAsync<TOperations, TResource, TResult>(operations, context);

    private static async ValueTask<Result<TResult>> UsingAsync<TOperations, TResource, TResult>(
        TOperations operations,
        StepContext context)
        where TOperations : struct, IAsyncUsingOperations<TResource, TResult>
    {
        var acquired = await operations.Acquire(context).ConfigureAwait(false);
        if (!acquired.IsOk)
        {
            return acquired.Error;
        }

        var resource = acquired.Value;
        CleanupState cleanup = default;
        try
        {
            return cleanup.Observe(await operations.Body(resource, context).ConfigureAwait(false));
        }
        catch (Exception exception)
        {
            cleanup.Observe(exception);
            throw;
        }
        finally
        {
            Exception? cleanupError;
            try
            {
                var result = await operations.Release(resource, context.DeferCancellation()).ConfigureAwait(false);
                cleanupError = result.IsOk ? null : InvalidCleanup(result.Error, operations.CleanupSite);
            }
            catch (Exception exception)
            {
                var site = operations.CleanupSite;
                cleanup.HandleException(exception, site.Cleanup, site.Owner);
                throw;
            }

            if (cleanupError is not null)
            {
                var site = operations.CleanupSite;
                throw cleanup.ReleaseFailure(cleanupError, site.Cleanup, site.Owner);
            }
        }
    }

    /// <summary>
    /// Disposes the resource, preferring <see cref="IAsyncDisposable"/> over <see cref="IDisposable"/>.
    /// </summary>
    /// <remarks>
    /// The generated code of a Using without a release step calls this, after admission and with cancellation
    /// deferred. An absent resource requires no disposal.
    /// </remarks>
    /// <typeparam name="TResource">The resource type.</typeparam>
    /// <param name="resource">The resource acquired by the Using site.</param>
    /// <param name="context">The context of the cleanup.</param>
    /// <returns>A successful unit result after disposal finishes.</returns>
    /// <exception cref="Exception">An exception thrown by the resource's disposer propagates to the cleanup helper.</exception>
    /// <exception cref="OperationCanceledException">The resource's disposer reports cancellation.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [StackTraceHidden]
    public ValueTask<Result<Unit>> ReleaseResourceAsync<TResource>(TResource resource, StepContext context)
        => new DisposeResource<TResource>(resource).RunAsync(context);

    private static Exception InvalidCleanup(Failure failure, (PlanNode? Cleanup, PlanNode? Owner) site)
        => CleanupState.InvalidCleanup(failure, site.Cleanup, site.Owner);
}
