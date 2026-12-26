using Confluent.Kafka;
using Confluent.Kafka.Admin;

namespace Mocha.Transport.Kafka;

internal static class KafkaTopicProvisioner
{
    /// <summary>
    /// Creates the topics that do not exist. A topic that exists is left as it is.
    /// </summary>
    public static async Task ProvisionAsync(
        KafkaDispatcher dispatcher,
        IReadOnlyList<KafkaTopic> topics,
        CancellationToken cancellationToken)
    {
        if (topics.Count == 0)
        {
            return;
        }

        var specifications = new List<TopicSpecification>(topics.Count);
        foreach (var topic in topics)
        {
            specifications.Add(
                new TopicSpecification
                {
                    Name = topic.Name,
                    // -1 asks the broker for its default.
                    NumPartitions = topic.Partitions ?? -1,
                    ReplicationFactor = topic.ReplicationFactor ?? -1
                });
        }

        try
        {
            await dispatcher.CreateTopicsAsync(specifications, cancellationToken).ConfigureAwait(false);
        }
        catch (CreateTopicsException ex)
            when (ex.Results.All(r => r.Error.Code is ErrorCode.NoError or ErrorCode.TopicAlreadyExists))
        {
            // The other topics of the request were created.
        }

        foreach (var topic in topics)
        {
            topic.IsProvisioned = true;
        }
    }
}
