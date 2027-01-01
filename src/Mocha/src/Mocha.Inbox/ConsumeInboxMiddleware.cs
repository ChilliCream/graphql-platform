using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Mocha.Inbox;

/// <summary>
/// Consumer middleware that checks the inbox for duplicate messages
/// and skips processing if the message has already been handled by the current consumer.
/// </summary>
/// <remarks>
/// This middleware runs in the consumer pipeline, after the transaction middleware,
/// so that the inbox claim participates in the same database transaction as the
/// handler's side-effects. If the transaction rolls back, the inbox claim is also
/// rolled back, allowing the message to be redelivered and reprocessed.
/// <para/>
/// Deduplication is scoped to each consumer type, so different handlers can independently
/// process the same message. This supports fan-out scenarios where a single message is
/// routed to multiple consumers.
/// </remarks>
public sealed class ConsumeInboxMiddleware(ILogger<ConsumeInboxMiddleware> logger)
{
    /// <summary>
    /// Atomically claims the incoming message via the inbox before processing.
    /// If the message has already been claimed by the same consumer type, processing is skipped.
    /// </summary>
    /// <remarks>
    /// Uses the claim-before-process pattern to prevent duplicate message processing under
    /// concurrent delivery. Instead of checking existence and then recording after processing
    /// (which is vulnerable to TOCTOU race conditions), this middleware atomically inserts the
    /// message ID and consumer type before processing. Only the consumer instance that
    /// successfully claims the message will execute the handler.
    /// <para/>
    /// When a database transaction is active (e.g. from the transaction middleware), the inbox
    /// claim INSERT participates in that transaction. This means the claim and the handler's
    /// business data commit or rollback atomically. If the process crashes after the claim
    /// but before the transaction commits, the claim is rolled back and the message can be
    /// redelivered safely.
    /// <para/>
    /// Resilience behavior:
    /// <list type="bullet">
    /// <item>If <see cref="IMessageInbox.TryClaimAsync"/> throws a transient error, the message is
    /// passed through to the handler to guarantee at-least-once delivery.</item>
    /// <item>If a repeat after a saga concurrency conflict finds the claim that an earlier run of
    /// the same delivery made, the attempt fails with that conflict.</item>
    /// </list>
    /// </remarks>
    /// <param name="context">The current consume context containing the message envelope and metadata.</param>
    /// <param name="next">The next middleware delegate in the consumer pipeline.</param>
    /// <returns>A value task that completes when the message has been processed or skipped.</returns>
    public async ValueTask InvokeAsync(IConsumeContext context, ConsumerDelegate next)
    {
        var activity = Activity.Current;
        var feature = context.Features.GetOrSet<InboxMiddlewareFeature>();

        if (feature.SkipInbox)
        {
            context.ReportDelivery(MessageDeliveryKind.InboxSkipped);
            activity?.SetTag("inbox.skipped", true);

            await next(context).ConfigureAwait(false);

            return;
        }

        if (context is IBatchConsumeContext batchContext)
        {
            await InvokeBatchAsync(batchContext, context, next, activity).ConfigureAwait(false);
            return;
        }

        var messageId = context.MessageId;

        if (messageId is null)
        {
            context.ReportDelivery(MessageDeliveryKind.InboxSkipped);
            await next(context).ConfigureAwait(false);

            return;
        }

        var consumerType = GetConsumerType(context);
        var inbox = context.Services.GetRequiredService<IMessageInbox>();

        if (context.Envelope is null)
        {
            // No envelope available to claim. Fall back to existence check to at
            // least skip known duplicates, then process without recording.
            try
            {
                if (await inbox
                    .ExistsAsync(messageId, consumerType, context.CancellationToken)
                    .ConfigureAwait(false))
                {
                    logger.MessageSkippedDueToInboxExists(messageId, consumerType);
                    context.ReportDelivery(MessageDeliveryKind.InboxDuplicate);

                    activity?.SetTag("inbox.claimed", false);

                    return;
                }

                context.ReportDelivery(MessageDeliveryKind.InboxSkipped);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.InboxExistsCheckFailed(messageId, ex);
                context.ReportDelivery(MessageDeliveryKind.InboxSkipped, ex);
            }

            activity?.SetTag("inbox.claimed", true);

            await next(context).ConfigureAwait(false);

            return;
        }

        // Claim-before-process: atomically insert the message ID and consumer type into the inbox.
        // Only the consumer instance that successfully claims the message will process it.
        var retry = context.Features.GetOrSet<RetryFeature>();
        var isDuplicate = false;

        try
        {
            isDuplicate = !await inbox
                .TryClaimAsync(context.Envelope, consumerType, context.CancellationToken)
                .ConfigureAwait(false);
            retry.HasInboxClaim |= !isDuplicate;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The claim may have been made before it failed.
            retry.HasInboxClaim = true;

            // The claim failed (e.g. transient DB error). We pass through to the handler
            // rather than dropping the message, preferring at-least-once over at-most-once delivery.
            logger.InboxClaimFailed(messageId, ex);
            context.ReportDelivery(MessageDeliveryKind.InboxSkipped, ex);
        }

        if (isDuplicate)
        {
            // A repeat after a conflict can find the claim of an earlier run of this delivery,
            // which was not rolled back. Skipping would lose the message.
            if (retry is { HasInboxClaim: true, RepeatedConflict: { } conflict })
            {
                ExceptionDispatchInfo.Throw(conflict);
            }

            // This consumer type already claimed this message, skip.
            logger.MessageSkippedDueToInboxExists(messageId, consumerType);
            context.ReportDelivery(MessageDeliveryKind.InboxDuplicate);

            activity?.SetTag("inbox.claimed", false);
            return;
        }

        activity?.SetTag("inbox.claimed", true);
        await next(context).ConfigureAwait(false);
    }

    private async ValueTask InvokeBatchAsync(
        IBatchConsumeContext batchContext,
        IConsumeContext context,
        ConsumerDelegate next,
        Activity? activity)
    {
        var consumerType = GetConsumerType(context);
        var inbox = context.Services.GetRequiredService<IMessageInbox>();
        var claimed = 0;
        var skipped = 0;
        var untracked = 0;

        var batch = batchContext.Message;

        for (var i = 0; i < batch.Count; i++)
        {
            var itemContext = batch.GetContext(i);
            var messageId = itemContext.MessageId;

            if (messageId is null)
            {
                itemContext.ReportDelivery(MessageDeliveryKind.InboxSkipped);
                untracked++;
                continue;
            }

            if (itemContext.Envelope is not { } envelope)
            {
                try
                {
                    if (await inbox
                        .ExistsAsync(messageId, consumerType, context.CancellationToken)
                        .ConfigureAwait(false))
                    {
                        logger.MessageSkippedDueToInboxExists(messageId, consumerType);
                        itemContext.ReportDelivery(MessageDeliveryKind.InboxDuplicate);
                        skipped++;
                    }
                    else
                    {
                        itemContext.ReportDelivery(MessageDeliveryKind.InboxSkipped);
                        untracked++;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    logger.InboxExistsCheckFailed(messageId, ex);
                    itemContext.ReportDelivery(MessageDeliveryKind.InboxSkipped, ex);
                    untracked++;
                }

                continue;
            }

            try
            {
                if (await inbox
                    .TryClaimAsync(envelope, consumerType, context.CancellationToken)
                    .ConfigureAwait(false))
                {
                    claimed++;
                }
                else
                {
                    logger.MessageSkippedDueToInboxExists(messageId, consumerType);
                    itemContext.ReportDelivery(MessageDeliveryKind.InboxDuplicate);
                    skipped++;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.InboxClaimFailed(messageId, ex);
                itemContext.ReportDelivery(MessageDeliveryKind.InboxSkipped, ex);
                untracked++;
            }
        }

        activity?.SetTag("inbox.batch.claimed", claimed);
        activity?.SetTag("inbox.batch.skipped", skipped);
        activity?.SetTag("inbox.batch.untracked", untracked);

        if (claimed == 0 && untracked == 0)
        {
            activity?.SetTag("inbox.claimed", false);
            return;
        }

        activity?.SetTag("inbox.claimed", true);
        await next(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets the consumer type name from the current context by reading the
    /// <see cref="ReceiveConsumerFeature.CurrentConsumer"/> identity.
    /// </summary>
    /// <param name="context">The current consume context.</param>
    /// <returns>The full type name of the current consumer, or <c>"unknown"</c> if not available.</returns>
    private static string GetConsumerType(IConsumeContext context)
    {
        var consumer = context.Features.Get<ReceiveConsumerFeature>()?.CurrentConsumer;
        return consumer?.Identity.FullName ?? "unknown";
    }

    /// <summary>
    /// Creates the middleware configuration that wires the inbox middleware into the consumer pipeline.
    /// </summary>
    /// <returns>A <see cref="ConsumerMiddlewareConfiguration"/> named "Inbox" for pipeline registration.</returns>
    public static ConsumerMiddlewareConfiguration Create()
        => new(
            static (ctx, next) =>
            {
                var logger = ctx.Services.GetRequiredService<ILogger<ConsumeInboxMiddleware>>();
                var middleware = new ConsumeInboxMiddleware(logger);
                return ctx => middleware.InvokeAsync(ctx, next);
            },
            "Inbox");
}

/// <summary>
/// Provides high-performance source-generated log methods for the inbox middleware.
/// </summary>
internal static partial class InboxMiddlewareLogs
{
    [LoggerMessage(
        LogLevel.Warning,
        "Inbox exists check failed for message {MessageId}. Message will be processed to avoid data loss.")]
    public static partial void InboxExistsCheckFailed(
        this ILogger logger,
        string messageId,
        Exception exception);

    [LoggerMessage(
        LogLevel.Warning,
        "Inbox claim failed for message {MessageId}. Message will be processed to avoid data loss.")]
    public static partial void InboxClaimFailed(
        this ILogger logger,
        string messageId,
        Exception exception);

    [LoggerMessage(
        LogLevel.Information,
        "Message {MessageId} skipped by inbox for consumer {ConsumerType}.")]
    public static partial void MessageSkippedDueToInboxExists(
        this ILogger logger,
        string messageId,
        string consumerType);
}
