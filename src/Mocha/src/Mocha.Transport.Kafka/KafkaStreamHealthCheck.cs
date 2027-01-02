namespace Mocha.Transport.Kafka;

/// <summary>
/// Reports the stream endpoints and their partitions that make no progress.
/// </summary>
internal sealed class KafkaStreamHealthCheck(KafkaMessagingTransport transport) : IMessageBusHealthCheck
{
    /// <inheritdoc />
    public ValueTask CheckAsync(MessageBusHealthContext context, CancellationToken cancellationToken)
    {
        foreach (var endpoint in transport.ReceiveEndpoints.OfType<KafkaStreamEndpoint>())
        {
            endpoint.CheckHealth(context);
        }

        return ValueTask.CompletedTask;
    }
}
