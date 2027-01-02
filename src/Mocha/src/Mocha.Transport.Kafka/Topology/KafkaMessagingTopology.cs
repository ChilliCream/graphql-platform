using System.Collections.Immutable;

namespace Mocha.Transport.Kafka;

/// <summary>
/// The topics of a Kafka transport.
/// </summary>
public sealed class KafkaMessagingTopology(
    KafkaMessagingTransport transport,
    Uri baseAddress,
    bool autoProvision)
    : MessagingTopology<KafkaMessagingTransport>(transport, baseAddress)
{
    private readonly Lock _lock = new();
    private ImmutableArray<KafkaTopic> _topics = [];

    /// <summary>
    /// Gets whether topics are created on the broker. A topic can override it.
    /// </summary>
    public bool AutoProvision => autoProvision;

    /// <summary>
    /// Gets the topics of this topology.
    /// </summary>
    public IReadOnlyList<KafkaTopic> Topics => _topics;

    /// <summary>
    /// Adds a topic, or returns the topic that already has the name.
    /// </summary>
    /// <param name="configuration">The configuration of the topic.</param>
    /// <returns>The topic with the name of the configuration.</returns>
    /// <exception cref="InvalidOperationException">Kafka does not allow the name.</exception>
    public KafkaTopic AddTopic(KafkaTopicConfiguration configuration)
    {
        KafkaTopicName.EnsureValid(configuration.Name);

        lock (_lock)
        {
            foreach (var existing in _topics)
            {
                if (existing.Name == configuration.Name)
                {
                    return existing;
                }
            }

            var topic = new KafkaTopic();

            configuration.Topology = this;
            topic.Initialize(configuration);
            topic.Complete();

            _topics = _topics.Add(topic);

            return topic;
        }
    }

    internal bool ShouldProvision(KafkaTopic topic) => topic.AutoProvision ?? autoProvision;
}
