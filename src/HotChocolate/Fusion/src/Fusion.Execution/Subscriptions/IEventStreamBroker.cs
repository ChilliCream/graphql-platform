using System.Runtime.CompilerServices;

namespace HotChocolate.Fusion.Subscriptions;

/// <summary>
/// Represents a broker connection that can consume event-stream messages for subscription fields.
/// </summary>
public interface IEventStreamBroker : IAsyncDisposable
{
    /// <summary>
    /// Subscribes to the specified topics for a subscription field.
    /// </summary>
    /// <param name="context">
    /// The subscription field context.
    /// </param>
    /// <param name="topics">
    /// The topics to consume as a single event stream.
    /// </param>
    /// <param name="cursor">
    /// The opaque base64 resume cursor supplied by the client, or <c>null</c> or empty to consume
    /// from the stream's default position.
    /// </param>
    /// <param name="cancellationToken">
    /// The cancellation token.
    /// </param>
    /// <remarks>
    /// The broker owns fan-in across the topic list and exposes it as one stream.
    /// Brokers may ignore or reject the resume cursor when resumption is not supported.
    /// The caller owns each yielded <see cref="EventMessage"/> and must dispose it after consuming it.
    /// </remarks>
    [Obsolete("Use StartSubscriptionAsync. This member will be removed in Hot Chocolate 17.")]
    IAsyncEnumerable<EventMessage> SubscribeAsync(
        ISubscriptionFieldContext context,
        string[] topics,
        string? cursor,
        CancellationToken cancellationToken);

    /// <summary>
    /// Starts a subscription to the specified topics for a subscription field and completes once
    /// it is established, or throws when it cannot be established. The default implementation
    /// calls <see cref="SubscribeAsync"/> when the subscription is first read.
    /// </summary>
    /// <param name="context">
    /// The subscription field context.
    /// </param>
    /// <param name="topics">
    /// The topics to consume as a single event stream.
    /// </param>
    /// <param name="cursor">
    /// The opaque base64 resume cursor supplied by the client, or <c>null</c> or empty to consume
    /// from the stream's default position.
    /// </param>
    /// <param name="cancellationToken">
    /// The cancellation token.
    /// </param>
    /// <returns>The established subscription.</returns>
    ValueTask<IEventStreamSubscription> StartSubscriptionAsync(
        ISubscriptionFieldContext context,
        string[] topics,
        string? cursor,
        CancellationToken cancellationToken)
        => new(new DefaultEventStreamSubscription(
            this,
            context,
            topics,
            cursor,
            cancellationToken));

    private sealed class DefaultEventStreamSubscription(
        IEventStreamBroker broker,
        ISubscriptionFieldContext context,
        string[] topics,
        string? cursor,
        CancellationToken startToken) : IEventStreamSubscription
    {
        public async IAsyncEnumerable<EventMessage> ReadEventsAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
#pragma warning disable CS0618 // Type or member is obsolete
            var messages = broker.SubscribeAsync(context, topics, cursor, startToken);
#pragma warning restore CS0618 // Type or member is obsolete

            await foreach (var message in messages
                .WithCancellation(cancellationToken)
                .ConfigureAwait(false))
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    message.Dispose();
                    cancellationToken.ThrowIfCancellationRequested();
                }

                yield return message;
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
