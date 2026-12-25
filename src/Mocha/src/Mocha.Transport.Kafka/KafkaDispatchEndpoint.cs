using Mocha.Middlewares;

namespace Mocha.Transport.Kafka;

/// <summary>
/// Publishes outbound messages to a Kafka topic. A dispatch completes when the broker has confirmed the
/// record.
/// </summary>
/// <param name="transport">The owning Kafka transport.</param>
public sealed class KafkaDispatchEndpoint(KafkaMessagingTransport transport)
    : DispatchEndpoint<KafkaDispatchEndpointConfiguration>(transport)
{
    /// <summary>
    /// Gets the topic the endpoint publishes to.
    /// </summary>
    public KafkaTopic Topic { get; private set; } = null!;

    protected override async ValueTask DispatchAsync(IDispatchContext context)
    {
        var envelope = context.Envelope ?? throw ThrowHelper.EnvelopeRequired();
        var cancellationToken = context.CancellationToken;
        // A tombstone names the types of the message that it deletes.
        var message = KafkaMessageEnvelopeFormatter.Format(
            envelope,
            context.MessageType?.TombstoneOf ?? context.MessageType);
        var dispatcher = transport.Dispatcher;

        // A topic of an endpoint that was created after the start is created on the first dispatch.
        if (!Topic.IsProvisioned && transport.Topology.ShouldProvision(Topic))
        {
            await KafkaTopicProvisioner
                .ProvisionAsync(dispatcher, [Topic], cancellationToken)
                .ConfigureAwait(false);
        }

        await dispatcher.ProduceAsync(Topic.Name, message, cancellationToken).ConfigureAwait(false);
    }

    protected override void OnInitialize(
        IMessagingConfigurationContext context,
        KafkaDispatchEndpointConfiguration configuration)
    {
        if (configuration.TopicName is null)
        {
            throw ThrowHelper.TopicNameRequired(configuration.Name);
        }
    }

    protected override void OnComplete(
        IMessagingConfigurationContext context,
        KafkaDispatchEndpointConfiguration configuration)
    {
        Topic = transport.Topology.Topics.First(t => t.Name == configuration.TopicName);
        Destination = Topic;

        // The default address names 'localhost', which a later process cannot resolve from a stored envelope.
        Address = new Uri($"{Transport.Schema}:t/{Topic.Name}");
    }
}
