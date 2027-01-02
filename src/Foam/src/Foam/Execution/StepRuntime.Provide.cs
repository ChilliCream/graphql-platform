using System.ComponentModel;
using System.Diagnostics;

namespace Foam;

public sealed partial class StepRuntime
{
    /// <summary>
    /// Obtains a resource and makes it available through the context for the asynchronous body.
    /// </summary>
    /// <typeparam name="TOperations">The operations struct.</typeparam>
    /// <typeparam name="TResource">The resource type.</typeparam>
    /// <typeparam name="TResult">The body result type.</typeparam>
    /// <param name="operations">A copy of the operations. Store state shared with the caller behind a reference.</param>
    /// <param name="context">The context before adding the resource.</param>
    /// <exception cref="ArgumentNullException">The supplied resource is null.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ValueTask<Result<TResult>> RunProvideAsync<TOperations, TResource, TResult>(
        TOperations operations,
        StepContext context)
        where TOperations : struct, IAsyncProvideOperations<TResource, TResult>
        where TResource : notnull
        => RunProvideAsync<TOperations, NoTranslation<TOperations>, TResource, TResult>(operations, context);

    /// <summary>
    /// Scopes a resource for the asynchronous body and translates cancellation of a newly scoped token to a failure.
    /// Cancellation of the enclosing token and cleanup faults are not translated.
    /// </summary>
    /// <typeparam name="TOperations">The operations struct.</typeparam>
    /// <typeparam name="TResource">The resource type.</typeparam>
    /// <typeparam name="TResult">The body result type.</typeparam>
    /// <param name="operations">A copy of the operations. Store state shared with the caller behind a reference.</param>
    /// <param name="context">The context before adding the resource.</param>
    /// <exception cref="ArgumentNullException">The supplied resource is null.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ValueTask<Result<TResult>> RunProvideWithCancellationAsync<TOperations, TResource, TResult>(
        TOperations operations,
        StepContext context)
        where TOperations : struct, IAsyncProvideCancellationOperations<TResource, TResult>
        where TResource : notnull
        => RunProvideAsync<TOperations, TranslateCancellation<TOperations, TResource, TResult>, TResource, TResult>(
            operations,
            context);

    private static async ValueTask<Result<TResult>> RunProvideAsync<TOperations, TTranslation, TResource, TResult>(
        TOperations operations,
        StepContext context)
        where TOperations : struct, IAsyncProvideOperations<TResource, TResult>
        where TTranslation : struct, ICancellationTranslation<TOperations>
        where TResource : notnull
    {
        var acquired = await operations.Acquire(context).ConfigureAwait(false);
        if (!acquired.IsOk)
        {
            return acquired.Error;
        }

        var resource =
            acquired.Value ?? throw ThrowHelper.NullScopeResource(operations.ResourceSite, typeof(TResource));
        var scoped = context.WithResource(resource);
        if (!TTranslation.Enabled)
        {
            return await operations.Body(scoped).ConfigureAwait(false);
        }

        try
        {
            return await operations.Body(scoped).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception)
        {
            if (!scoped.IsOwnCancellation(exception, context))
            {
                throw;
            }

            context.CancellationToken.ThrowIfCancellationRequested();
            return TTranslation.OnCancellation(ref operations);
        }
    }

    private interface ICancellationTranslation<TOperations>
    {
        static abstract bool Enabled { get; }
        static abstract Failure OnCancellation(ref TOperations operations);
    }

    [StackTraceHidden]
    private readonly struct NoTranslation<TOperations> : ICancellationTranslation<TOperations>
    {
        public static bool Enabled => false;

        public static Failure OnCancellation(ref TOperations operations) => throw new UnreachableException();
    }

    [StackTraceHidden]
    private readonly struct TranslateCancellation<TOperations, TResource, TResult>
        : ICancellationTranslation<TOperations>
        where TOperations : struct, IAsyncProvideCancellationOperations<TResource, TResult>
        where TResource : notnull
    {
        public static bool Enabled => true;

        public static Failure OnCancellation(ref TOperations operations) => operations.OnCancellation();
    }
}
