using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mocha.Middlewares;
using Mocha.Sagas;

namespace Mocha;

/// <summary>
/// A consumer middleware that implements in-process retry with configurable backoff strategies
/// when transient failures occur. Each execution uses a fresh service scope and context,
/// while retry state is shared across the operation.
/// </summary>
internal sealed class ConsumerRetryMiddleware(
    ImmutableArray<ExceptionPolicyRule> exceptionPolicyRules,
    Consumer consumer,
    IConsumerExecutionStrategy executionStrategy,
    TimeProvider timeProvider,
    ILogger<ConsumerRetryMiddleware> logger)
{
    private const int MaxConflictRepeats = 10;

    public async ValueTask InvokeAsync(IConsumeContext context, ConsumerDelegate next)
    {
        // Read delayed retry count from headers (set by redelivery middleware).
        var delayedRetryCount = 0;

        if (context.Headers.TryGetValue(MessageHeaders.Retry.DelayedRetryCount.Key, out var headerValue))
        {
            delayedRetryCount = RedeliveryExecutor.ParseDelayedRetryCount(headerValue);
        }

        // Expose retry state to handlers via features.
        var retryState = context.Features.GetOrSet<RetryFeature>();
        retryState.DelayedRetryCount = delayedRetryCount;
        retryState.ImmediateRetryCount = 0;

        await RetryExecutor
            .ExecuteAsync(
                exceptionPolicyRules,
                (next, context, retryState, consumer, executionStrategy, timeProvider, logger),
                static (s) => s.executionStrategy.ExecuteAsync(
                    s.context,
                    ct => ExecuteRepeatingConflictsAsync(
                        s.next,
                        s.context,
                        s.retryState,
                        s.consumer,
                        ct)),
                onRetry: static (s, exception, attempt, delay) =>
                {
                    s.logger.RetryingMessage(exception, s.context.MessageId, s.consumer.Name, attempt, delay);
                    var isParked = delay > TimeSpan.Zero;
                    s.context.ReportDelivery(
                        MessageDeliveryKind.Retrying,
                        exception,
                        delay: delay,
                        parked: isParked ? ParkedDeliveryKind.Retry : null,
                        dueTime: isParked ? s.timeProvider.GetUtcNow() + delay : null);
                },
                onDiscard: static (s, exception) =>
                {
                    s.logger.MessageDiscarded(exception, s.context.MessageId);
                    s.context.ReportDelivery(MessageDeliveryKind.Discarded, exception);
                },
                timeProvider,
                context.CancellationToken,
                onExhausted: static (s, exception)
                    => s.context.ReportDelivery(MessageDeliveryKind.RetriesExhausted, exception))
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Executes one consumer attempt, and runs it again at once while its saga step fails with a
    /// conflict.
    /// </summary>
    private static async ValueTask ExecuteRepeatingConflictsAsync(
        ConsumerDelegate next,
        IConsumeContext context,
        RetryFeature retryState,
        Consumer consumer,
        CancellationToken cancellationToken)
    {
        var repeats = 0;
        retryState.RepeatedConflict = null;
        retryState.CreatedSagaId = null;
        retryState.HasInboxClaim = false;

        while (await ExecuteAttemptAsync(
                next,
                context,
                retryState,
                consumer,
                canRepeat: repeats < MaxConflictRepeats,
                cancellationToken)
            .ConfigureAwait(false))
        {
            repeats++;
        }
    }

    /// <summary>
    /// Executes one consumer attempt on a clone of the context in a new service scope. Returns
    /// true when the attempt has to run again.
    /// </summary>
    private static async ValueTask<bool> ExecuteAttemptAsync(
        ConsumerDelegate next,
        IConsumeContext context,
        RetryFeature retryState,
        Consumer consumer,
        bool canRepeat,
        CancellationToken cancellationToken)
    {
        var scope = context.Services.CreateAsyncScope();

        try
        {
            var accessor = scope.ServiceProvider.GetRequiredService<ConsumeContextAccessor>();
            var pool = scope.ServiceProvider.GetRequiredService<IMessagingPools>().ReceiveContext;
            ReceiveContext? pooledContext = null;
            var attempt = context is ReceiveContext receiveContext
                ? pooledContext = receiveContext.CopyTo(pool.Get(), scope.ServiceProvider)
                : context.Clone(scope.ServiceProvider);

            try
            {
                // The receive pipeline sets CurrentConsumer on the receive context's consumer
                // feature, which the attempt reads through its clone. A batch context has no
                // consumer feature, so the attempt gets one of its own. Set() initializes pooled
                // features, which clears CurrentConsumer, so it is assigned after the feature is
                // added.
                if (attempt.Features.Get<ReceiveConsumerFeature>() is null)
                {
                    var consumerFeature = new ReceiveConsumerFeature();
                    attempt.Features.Set(consumerFeature);
                    consumerFeature.CurrentConsumer = consumer;
                }

                attempt.CancellationToken = cancellationToken;
                accessor.Context = attempt;

                context.Headers.TryGetValue(
                    MessageHeaders.Retry.AttemptCount.Key,
                    out var previousAttempts);
                retryState.CurrentAttempt =
                    RedeliveryExecutor.ParseDelayedRetryCount(previousAttempts)
                    + retryState.ImmediateRetryCount
                    + 1;

                attempt.ReportDelivery(MessageDeliveryKind.AttemptStarted);
                await next(attempt).ConfigureAwait(false);
                attempt.ReportDelivery(MessageDeliveryKind.AttemptSucceeded);
                return false;
            }
            catch (Exception ex)
            {
                if (canRepeat
                    && !cancellationToken.IsCancellationRequested
                    && attempt.Features.Get<SagaFeature>() is { } sagaFeature
                    && ReferenceEquals(sagaFeature.Conflict, ex))
                {
                    // The repeat is the same attempt, so this run is not a failed one.
                    attempt.ReportDelivery(MessageDeliveryKind.SagaConflict, ex);
                    retryState.RepeatedConflict = ex;
                    return true;
                }

                attempt.ReportDelivery(MessageDeliveryKind.AttemptFailed, ex);

                // Counts every failed attempt, including the ones the execution strategy repeats.
                retryState.ImmediateRetryCount++;
                throw;
            }
            finally
            {
                accessor.Context = null;

                if (pooledContext is not null)
                {
                    pool.Return(pooledContext);
                }
            }
        }
        finally
        {
            await scope.DisposeAsync().ConfigureAwait(false);
        }
    }

    public static ConsumerMiddlewareConfiguration Create()
        => new(
            static (context, next) =>
            {
                var feature = context.GetExceptionPolicyFeature();
                var middleware = new ConsumerRetryMiddleware(
                    feature?.Rules.ToImmutableArray() ?? [],
                    context.Consumer,
                    context.GetConsumerExecutionStrategy(),
                    context.Services.GetTimeProvider(),
                    context.Services.GetRequiredService<ILogger<ConsumerRetryMiddleware>>());

                return ctx => middleware.InvokeAsync(ctx, next);
            },
            "Retry");
}

file static class Extensions
{
    /// <summary>
    /// Resolves the exception policy of the endpoints the consumer is bound to, falling back to the bus policy
    /// when the consumer is not bound to an endpoint.
    /// </summary>
    public static ExceptionPolicyFeature? GetExceptionPolicyFeature(this ConsumerMiddlewareFactoryContext context)
    {
        var router = context.Services.GetRequiredService<IMessageRouter>();
        ReceiveEndpoint? resolvedEndpoint = null;
        ExceptionPolicyFeature? resolvedFeature = null;

        foreach (var route in router.GetInboundByConsumer(context.Consumer))
        {
            if (route.Endpoint is not { } endpoint)
            {
                continue;
            }

            var feature = ExceptionPolicyResolver.Resolve(context.Services, endpoint);

            if (resolvedEndpoint is null)
            {
                resolvedEndpoint = endpoint;
                resolvedFeature = feature;
            }
            else if (!ReferenceEquals(resolvedFeature, feature))
            {
                throw ThrowHelper.ConsumerExceptionPolicyConflict(
                    context.Consumer.Name,
                    resolvedEndpoint.Name,
                    endpoint.Name);
            }
        }

        if (resolvedEndpoint is null)
        {
            return context.Services.GetRequiredService<IFeatureCollection>().Get<ExceptionPolicyFeature>();
        }

        return resolvedFeature;
    }

    /// <summary>
    /// Resolves the bus-level consumer execution strategy, falling back to direct execution.
    /// </summary>
    public static IConsumerExecutionStrategy GetConsumerExecutionStrategy(this ConsumerMiddlewareFactoryContext context)
    {
        var busFeatures = context.Services.GetRequiredService<IFeatureCollection>();

        return busFeatures.Get<ConsumerExecutionStrategyFeature>()?.Strategy
            ?? DirectConsumerExecutionStrategy.Instance;
    }
}
