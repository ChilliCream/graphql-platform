using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mocha.Middlewares;

namespace Mocha.Inbox;

/// <summary>
/// Consumer middleware that checks the inbox for duplicate messages
/// and skips processing if the message has already been handled by the current consumer.
/// </summary>
/// <remarks>
/// When <see cref="IMessageInbox.IsClaimTransactionalAsync"/> returns <c>true</c>, the message is
/// claimed before the handler runs, and the claim is rolled back with the handler's changes.
/// Otherwise the message is recorded after the handler succeeded, so a crash or a concurrent
/// delivery can run a handler twice.
/// <para/>
/// Deduplication is scoped to each consumer type, so different handlers can independently
/// process the same message. This supports fan-out scenarios where a single message is
/// routed to multiple consumers.
/// <para/>
/// A batch handler receives only the messages of a batch that are not recorded yet. A message ID
/// that occurs several times in a batch is passed once, and messages without an ID are always
/// passed.
/// </remarks>
public sealed class ConsumeInboxMiddleware(ILogger<ConsumeInboxMiddleware> logger)
{
    private static readonly TimeSpan s_recordTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Runs the handler unless the same consumer type has already processed the incoming message.
    /// </summary>
    /// <remarks>
    /// A failed existence check or claim does not stop processing: the message is passed to the
    /// handler. A record that throws fails the message.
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
            // No message ID, cannot deduplicate - pass through.
            await next(context).ConfigureAwait(false);

            return;
        }

        var consumerType = GetConsumerType(context);
        var inbox = context.Services.GetRequiredService<IMessageInbox>();

        var envelope = GetEnvelope(context, messageId);

        // A claim outside a transaction outlives a failed handler, so only a success is recorded.
        // Without an envelope there is nothing to claim or record.
        if (envelope is null
            || !await inbox
                .IsClaimTransactionalAsync(context.CancellationToken)
                .ConfigureAwait(false))
        {
            if (await ExistsAsync(inbox, messageId, consumerType, context.CancellationToken)
                .ConfigureAwait(false))
            {
                logger.MessageSkippedDueToInboxExists(messageId, consumerType);

                activity?.SetTag("inbox.claimed", false);

                return;
            }

            activity?.SetTag("inbox.claimed", true);

            await next(context).ConfigureAwait(false);

            if (envelope is not null)
            {
                using var timeout = CreateRecordTimeout(context);

                await inbox
                    .RecordAsync(envelope, consumerType, timeout.Token)
                    .ConfigureAwait(false);
            }

            return;
        }

        // Claim-before-process: atomically insert the message ID and consumer type into the inbox.
        // Only the consumer instance that successfully claims the message will process it.
        try
        {
            if (!await inbox
                .TryClaimAsync(envelope, consumerType, context.CancellationToken)
                .ConfigureAwait(false))
            {
                // This consumer type already claimed this message, skip.
                logger.MessageSkippedDueToInboxExists(messageId, consumerType);

                activity?.SetTag("inbox.claimed", false);
                return;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The claim failed (e.g. transient DB error). We pass through to the handler
            // rather than dropping the message, preferring at-least-once over at-most-once delivery.
            logger.InboxClaimFailed(messageId, ex);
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
        var isClaimTransactional = await inbox
            .IsClaimTransactionalAsync(context.CancellationToken)
            .ConfigureAwait(false);
        List<MessageEnvelope>? pending = null;
        var claimed = 0;
        var skipped = 0;
        var untracked = 0;

        var batch = batchContext.Message;
        var accepted = new List<int>(batch.Count);
        var messageIds = new HashSet<string>(batch.Count, StringComparer.Ordinal);

        for (var i = 0; i < batch.Count; i++)
        {
            var itemContext = batch.GetContext(i);
            var messageId = itemContext.MessageId;

            if (itemContext.Features.TryGet<InboxMiddlewareFeature>(out var itemFeature)
                && itemFeature.SkipInbox)
            {
                untracked++;
                accepted.Add(i);
                continue;
            }

            if (messageId is null)
            {
                untracked++;
                accepted.Add(i);
                continue;
            }

            if (!messageIds.Add(messageId))
            {
                logger.MessageSkippedDueToInboxExists(messageId, consumerType);
                skipped++;
                continue;
            }

            var envelope = GetEnvelope(itemContext, messageId);

            if (envelope is null || !isClaimTransactional)
            {
                if (await ExistsAsync(inbox, messageId, consumerType, context.CancellationToken)
                    .ConfigureAwait(false))
                {
                    logger.MessageSkippedDueToInboxExists(messageId, consumerType);
                    skipped++;
                }
                else if (envelope is null)
                {
                    untracked++;
                    accepted.Add(i);
                }
                else
                {
                    (pending ??= []).Add(envelope);
                    accepted.Add(i);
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
                    accepted.Add(i);
                }
                else
                {
                    logger.MessageSkippedDueToInboxExists(messageId, consumerType);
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
                untracked++;
                accepted.Add(i);
            }
        }

        claimed += pending?.Count ?? 0;

        activity?.SetTag("inbox.batch.claimed", claimed);
        activity?.SetTag("inbox.batch.skipped", skipped);
        activity?.SetTag("inbox.batch.untracked", untracked);

        if (accepted.Count == 0)
        {
            activity?.SetTag("inbox.claimed", false);
            return;
        }

        activity?.SetTag("inbox.claimed", true);

        if (accepted.Count == batch.Count)
        {
            await next(context).ConfigureAwait(false);
        }
        else if (batchContext is INarrowableBatchConsumeContext narrowable)
        {
            // A retry attempts the original batch again, so it is narrowed for this attempt only.
            await InvokeNarrowedAsync(narrowable.Narrow(accepted), next).ConfigureAwait(false);
        }
        else
        {
            logger.InboxBatchNotNarrowed(consumerType);
            await next(context).ConfigureAwait(false);
        }

        if (pending is not null)
        {
            using var timeout = CreateRecordTimeout(context);

            foreach (var envelope in pending)
            {
                await inbox
                    .RecordAsync(envelope, consumerType, timeout.Token)
                    .ConfigureAwait(false);
            }
        }
    }

    private static async ValueTask InvokeNarrowedAsync(
        IConsumeContext narrowed,
        ConsumerDelegate next)
    {
        var accessor = narrowed.Services.GetRequiredService<ConsumeContextAccessor>();
        var previous = accessor.Context;
        accessor.Context = narrowed;

        try
        {
            await next(narrowed).ConfigureAwait(false);
        }
        finally
        {
            accessor.Context = previous;
        }
    }

    // A receive middleware can set the ID of the context, and the inbox has to claim and record
    // the ID that it checks.
    private static MessageEnvelope? GetEnvelope(IConsumeContext context, string messageId)
    {
        var envelope = context.Envelope;

        return envelope is null || envelope.MessageId == messageId
            ? envelope
            : new MessageEnvelope(envelope) { MessageId = messageId };
    }

    private async ValueTask<bool> ExistsAsync(
        IMessageInbox inbox,
        string messageId,
        string consumerType,
        CancellationToken cancellationToken)
    {
        try
        {
            return await inbox
                .ExistsAsync(messageId, consumerType, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.InboxExistsCheckFailed(messageId, ex);
            return false;
        }
    }

    // The handler succeeded, so the record does not observe the consume token. The time limit is
    // shared by all records of a delivery.
    private static CancellationTokenSource CreateRecordTimeout(IConsumeContext context)
        => new(s_recordTimeout, context.Services.GetService<TimeProvider>() ?? TimeProvider.System);

    /// <summary>
    /// Gets the consumer type name from the current context by reading the
    /// <see cref="ReceiveConsumerFeature.CurrentConsumer"/> identity.
    /// </summary>
    /// <param name="context">The current consume context.</param>
    /// <returns>The full type name of the current consumer, or <c>"unknown"</c> if not available.</returns>
    private static string GetConsumerType(IConsumeContext context)
    {
        var consumer = context.Features.Get<ReceiveConsumerFeature>()?.CurrentConsumer;
        var consumerType = consumer?.Identity.FullName ?? "unknown";

        return context.Endpoint is StreamEndpoint stream
            ? stream.GetInboxConsumerKey(consumerType)
            : consumerType;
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
        LogLevel.Warning,
        "The batch context of consumer {ConsumerType} cannot be narrowed. "
            + "The handler receives the whole batch, including processed messages.")]
    public static partial void InboxBatchNotNarrowed(this ILogger logger, string consumerType);

    [LoggerMessage(
        LogLevel.Information,
        "Message {MessageId} skipped by inbox for consumer {ConsumerType}.")]
    public static partial void MessageSkippedDueToInboxExists(
        this ILogger logger,
        string messageId,
        string consumerType);
}
