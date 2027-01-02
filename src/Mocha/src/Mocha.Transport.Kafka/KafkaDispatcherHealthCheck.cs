namespace Mocha.Transport.Kafka;

/// <summary>
/// Reports the transport as unhealthy after a fatal producer error, until the broker confirms a record
/// again.
/// </summary>
internal sealed class KafkaDispatcherHealthCheck(KafkaMessagingTransport transport) : IMessageBusHealthCheck
{
    /// <inheritdoc />
    public ValueTask CheckAsync(MessageBusHealthContext context, CancellationToken cancellationToken)
    {
        if (transport.IsStarted && transport.Dispatcher.UnhealthyError is { } error)
        {
            context.ReportUnhealthy(transport.Name, ThrowHelper.ProducerFailedReason(error.Code));
        }

        return ValueTask.CompletedTask;
    }
}
