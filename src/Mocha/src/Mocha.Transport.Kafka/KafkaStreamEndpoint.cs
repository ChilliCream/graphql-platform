using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;

namespace Mocha.Transport.Kafka;

/// <summary>
/// The stream endpoint of a Kafka topic and a group.
/// </summary>
internal sealed class KafkaStreamEndpoint(KafkaMessagingTransport transport)
    : StreamEndpoint<ConsumeResult<byte[]?, byte[]>>(transport)
{
    private KafkaStreamConsumer? _consumer;
    private bool _isStopped;

    /// <summary>
    /// The reader of the topic while the endpoint is started.
    /// </summary>
    internal KafkaStreamConsumer? Consumer => _consumer;

    protected override void OnDiscoverTopology(
        IMessagingConfigurationContext context,
        ReceiveEndpointConfiguration configuration)
        => Source = transport.Topology.AddTopic(
            new KafkaTopicConfiguration { Name = StreamName, Origin = TopologyOrigin.Endpoint });

    protected override void OnComplete(
        IMessagingConfigurationContext context,
        ReceiveEndpointConfiguration configuration)
    {
        base.OnComplete(context, configuration);

        Address = new Uri(
            $"{Transport.Schema}:stream/{StreamName}/{Uri.EscapeDataString(Group)}");
    }

    protected override ValueTask OnStartAsync(
        IMessagingRuntimeContext context,
        CancellationToken cancellationToken)
    {
        // A handler of the stopped endpoint can still run, next to one of the same partition.
        if (_isStopped)
        {
            throw ThrowHelper.StreamEndpointRestarted(StreamName, Group);
        }

        var timeProvider = context.Services.GetRequiredService<TimeProvider>();

        _consumer = new KafkaStreamConsumer(
            StreamName,
            transport.CreateConsumerConfig(Group),
            Logger,
            timeProvider);

        _consumer.Start(
            new StreamProcessor<ConsumeResult<byte[]?, byte[]>>(
                this,
                _consumer,
                ExecuteRecordAsync,
                timeProvider,
                Logger));

        return default;
    }

    protected override async ValueTask OnStopAsync(
        IMessagingRuntimeContext context,
        CancellationToken cancellationToken)
    {
        if (_consumer is { } consumer)
        {
            _consumer = null;
            _isStopped = true;
            await consumer.StopAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    protected override void ConfigureContext(ReceiveContext context, ConsumeResult<byte[]?, byte[]> record)
    {
        MessageEnvelope envelope;

        try
        {
            envelope = KafkaMessageEnvelopeParser.Parse(record, StreamName);
        }
        catch (Exception ex)
        {
            throw ThrowHelper.UnreadableRecord(ex);
        }

        // Assigned on its own, because a 'null' array converts to an empty key and not to no key.
        ReadOnlyMemory<byte>? key = null;

        if (record.Message.Key is { } bytes)
        {
            key = bytes;
        }

        context.SetEnvelope(envelope);
        context.Features
            .GetOrSet<StreamRecordFeature>()
            .Set(
                StreamName,
                Group,
                record.Partition.Value,
                record.Offset.Value,
                key,
                record.Message.Timestamp.Type == TimestampType.NotAvailable
                    ? null
                    : DateTimeOffset.FromUnixTimeMilliseconds(record.Message.Timestamp.UnixTimestampMs));
    }

    private ValueTask ExecuteRecordAsync(
        ConsumeResult<byte[]?, byte[]> record,
        CancellationToken cancellationToken)
    {
        // A record without a value deletes its key. There is nothing to handle.
        if (record.Message.Value is null)
        {
            RecordPassedOver();
            return default;
        }

        return ProcessAsync(record, cancellationToken);
    }
}
