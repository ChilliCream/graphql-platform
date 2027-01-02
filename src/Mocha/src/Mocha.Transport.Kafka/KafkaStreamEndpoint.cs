using System.Globalization;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mocha.Configuration.Faults;
using Mocha.Middlewares;
using KafkaHeaders = Confluent.Kafka.Headers;

namespace Mocha.Transport.Kafka;

/// <summary>
/// The stream endpoint of a Kafka topic and a group.
/// </summary>
internal sealed class KafkaStreamEndpoint(KafkaMessagingTransport transport)
    : StreamEndpoint<ConsumeResult<byte[]?, byte[]>>(transport)
{
    private TimeProvider _timeProvider = null!;
    private volatile KafkaStreamConsumer? _consumer;
    private bool _isStopped;
    private KafkaTopic? _errorTopic;

    /// <summary>
    /// The reader of the topic while the endpoint is started.
    /// </summary>
    internal KafkaStreamConsumer? Consumer => _consumer;

    /// <summary>
    /// The topic of the dead-letter copies of the group.
    /// </summary>
    internal string ErrorTopicName { get; private set; } = null!;

    public override string MessagingSystem => "kafka";

    public override bool AcceptsReleases => KafkaTopicName.IsValid(ErrorTopicName);

    /// <summary>
    /// Reports what keeps a started endpoint from making progress.
    /// </summary>
    public void CheckHealth(MessageBusHealthContext context)
    {
        if (_consumer is not { } consumer)
        {
            return;
        }

        var name = $"{Transport.Name}/{StreamName}/{Group}";

        if (consumer.UnhealthyError is { } error)
        {
            context.ReportUnhealthy(name, ThrowHelper.ConsumerFailedReason(StreamName, Group, error.Code));
        }

        consumer.Processor.CheckHealth(context, name);
    }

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

        ErrorTopicName = $"{StreamName}_{Group}_error";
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

        _timeProvider = context.Services.GetRequiredService<TimeProvider>();

        var consumer = new KafkaStreamConsumer(
            StreamName,
            transport.CreateConsumerConfig(Group),
            Logger,
            _timeProvider);

        consumer.Start(
            new StreamProcessor<ConsumeResult<byte[]?, byte[]>>(
                this,
                consumer,
                ExecuteRecordAsync,
                DeadLetterAsync,
                _timeProvider,
                Logger));

        _consumer = consumer;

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

    protected override bool IsTombstone(ConsumeResult<byte[]?, byte[]> record)
        => record.Message.Value is null;

    /// <summary>
    /// The message type that a record has when it runs, or <c>null</c> when the endpoint does not
    /// know it.
    /// </summary>
    /// <exception cref="Exception">A header that names a type cannot be read.</exception>
    public MessageType? ResolveMessageType(ConsumeResult<byte[]?, byte[]> record)
    {
        var isTombstone = IsTombstone(record);

        // Without a handler or without a key there is no tombstone, and no header has to be read.
        if (isTombstone && (!HandlesTombstones || record.Message.Key is null))
        {
            return null;
        }

        var (messageType, enclosedMessageTypes) =
            KafkaMessageEnvelopeParser.ParseMessageTypes(record);

        return ResolveMessageType(messageType, enclosedMessageTypes, isTombstone);
    }

    /// <summary>
    /// Makes sure that the error topic of the group can be used. Throws when it cannot and the
    /// configuration can dead-letter a record. Every other endpoint only warns, because only a
    /// release would use the topic.
    /// </summary>
    public async Task PrepareErrorTopicAsync(CancellationToken cancellationToken)
    {
        if (!KafkaTopicName.IsValid(ErrorTopicName))
        {
            if (NeedsDeadLetters)
            {
                throw ThrowHelper.InvalidErrorTopicName(StreamName, Group, ErrorTopicName);
            }

            Logger.ErrorTopicNameInvalid(ErrorTopicName, StreamName, Group);
            return;
        }

        // Added at the start, so that the transport does not create it with the topics that must exist.
        var topic = transport.Topology.AddTopic(
            new KafkaTopicConfiguration { Name = ErrorTopicName, Origin = TopologyOrigin.Endpoint });
        _errorTopic = topic;

        if (topic.IsProvisioned)
        {
            return;
        }

        bool exists;

        try
        {
            exists = await transport.Dispatcher
                .TopicExistsAsync(topic.Name, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (DescribeTopicsException ex)
        {
            if (NeedsDeadLetters)
            {
                throw ThrowHelper.ErrorTopicUnusable(StreamName, Group, topic.Name, ex);
            }

            Logger.ErrorTopicUnusable(ex, topic.Name, StreamName, Group);
            return;
        }
        catch (KafkaException ex)
        {
            Logger.ErrorTopicUnknown(ex, topic.Name, StreamName, Group);
            return;
        }

        if (exists)
        {
            topic.IsProvisioned = true;
            return;
        }

        if (!transport.Topology.ShouldProvision(topic))
        {
            if (NeedsDeadLetters)
            {
                throw ThrowHelper.ErrorTopicMissing(StreamName, Group, topic.Name);
            }

            Logger.ErrorTopicMissing(topic.Name, StreamName, Group);
            return;
        }

        try
        {
            await KafkaTopicProvisioner
                .ProvisionAsync(transport.Dispatcher, [topic], cancellationToken)
                .ConfigureAwait(false);
        }
        catch (KafkaException ex)
        {
            if (NeedsDeadLetters)
            {
                throw ThrowHelper.ErrorTopicUnusable(StreamName, Group, topic.Name, ex);
            }

            Logger.ErrorTopicUnusable(ex, topic.Name, StreamName, Group);
        }
    }

    private ValueTask<bool> ExecuteRecordAsync(
        ConsumeResult<byte[]?, byte[]> record,
        CancellationToken cancellationToken)
    {
        // A record without a value deletes its key. It runs only when a handler takes its tombstone.
        if (IsTombstone(record) && !IsTaken(record))
        {
            RecordPassedOver(record.Partition.Value);
            return new ValueTask<bool>(false);
        }

        return ProcessAsync(record, cancellationToken);
    }

    private bool IsTaken(ConsumeResult<byte[]?, byte[]> record)
    {
        try
        {
            return ResolveMessageType(record) is not null;
        }
        catch (Exception)
        {
            // The pipeline fails on the same header and reports the record as unreadable.
            return true;
        }
    }

    // Written to the broker directly: the outbox stores a body as JSON, which an unreadable record may
    // not be.
    private async Task DeadLetterAsync(
        ConsumeResult<byte[]?, byte[]> record,
        Exception exception,
        CancellationToken cancellationToken)
    {
        // The broker can have been away at the start.
        if (_errorTopic is { IsProvisioned: false } topic
            && transport.Topology.ShouldProvision(topic))
        {
            // Asked first, because creating a topic that exists fails without the permission to create it.
            topic.IsProvisioned = await transport.Dispatcher
                .TopicExistsAsync(topic.Name, CancellationToken.None)
                .ConfigureAwait(false);

            if (!topic.IsProvisioned)
            {
                await KafkaTopicProvisioner
                    .ProvisionAsync(transport.Dispatcher, [topic], CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }

        var fault = FaultExceptionInfo.From(exception);
        var time = _timeProvider.GetUtcNow();

        try
        {
            var copy = CreateCopy(record, fault, time, withDetails: true);
            await ProduceCopyAsync(copy, cancellationToken).ConfigureAwait(false);
        }
        catch (ProduceException<byte[]?, byte[]> ex)
            when (ex.Error.Code is ErrorCode.MsgSizeTooLarge or ErrorCode.RecordListTooLarge)
        {
            var copy = CreateCopy(record, fault, time, withDetails: false);
            await ProduceCopyAsync(copy, cancellationToken).ConfigureAwait(false);
        }
    }

    private ValueTask ProduceCopyAsync(
        Message<byte[]?, byte[]> copy,
        CancellationToken cancellationToken)
    {
        // The assignment can end while the error topic is created or a write is refused. A write
        // that is on its way is not cancelled.
        cancellationToken.ThrowIfCancellationRequested();

        return transport.Dispatcher.ProduceAsync(ErrorTopicName, copy, CancellationToken.None);
    }

    // The key, the value and the headers of the record as they are, and the failure after them. Without a
    // timestamp the producer uses the current time, so the retention does not delete the copy early.
    private Message<byte[]?, byte[]> CreateCopy(
        ConsumeResult<byte[]?, byte[]> record,
        FaultExceptionInfo fault,
        DateTimeOffset time,
        bool withDetails)
    {
        var headers = new KafkaHeaders();

        if (record.Message.Headers is { } original)
        {
            foreach (var header in original)
            {
                headers.Add(header.Key, header.GetValueBytes());
            }
        }

        headers.AddText(MessageHeaders.Fault.ExceptionType.Key, fault.ExceptionType);

        if (withDetails)
        {
            headers.AddText(MessageHeaders.Fault.Message.Key, fault.Message);
            headers.AddText(MessageHeaders.Fault.StackTrace.Key, fault.StackTrace);
        }

        headers.AddText(MessageHeaders.Fault.Timestamp.Key, time.ToString("O"));
        headers.AddText(MessageHeaders.Fault.Stream.Key, StreamName);
        headers.AddText(MessageHeaders.Fault.Group.Key, Group);
        headers.AddText(
            MessageHeaders.Fault.Partition.Key,
            record.Partition.Value.ToString(CultureInfo.InvariantCulture));
        headers.AddText(
            MessageHeaders.Fault.Offset.Key,
            record.Offset.Value.ToString(CultureInfo.InvariantCulture));

        return new Message<byte[]?, byte[]>
        {
            Key = record.Message.Key,
            Value = record.Message.Value,
            Headers = headers
        };
    }
}

internal static partial class KafkaStreamEndpointLogs
{
    [LoggerMessage(
        LogLevel.Warning,
        "The error topic '{ErrorTopic}' of '{Stream}' for the group '{Group}' is not a valid topic name, "
        + "so no record can be released.")]
    public static partial void ErrorTopicNameInvalid(
        this ILogger logger,
        string errorTopic,
        string stream,
        string group);

    [LoggerMessage(
        LogLevel.Warning,
        "The error topic '{ErrorTopic}' of '{Stream}' for the group '{Group}' does not exist and is not "
        + "provisioned, so no record can be released.")]
    public static partial void ErrorTopicMissing(
        this ILogger logger,
        string errorTopic,
        string stream,
        string group);

    [LoggerMessage(
        LogLevel.Warning,
        "The error topic '{ErrorTopic}' of '{Stream}' for the group '{Group}' cannot be used.")]
    public static partial void ErrorTopicUnusable(
        this ILogger logger,
        Exception exception,
        string errorTopic,
        string stream,
        string group);

    [LoggerMessage(
        LogLevel.Warning,
        "It is unknown whether the error topic '{ErrorTopic}' of '{Stream}' for the group '{Group}' "
        + "exists, because the broker did not answer.")]
    public static partial void ErrorTopicUnknown(
        this ILogger logger,
        Exception exception,
        string errorTopic,
        string stream,
        string group);
}
