using System.Globalization;
using Confluent.Kafka;
using Mocha.Transport.Kafka.Properties;

namespace Mocha.Transport.Kafka;

internal static class ThrowHelper
{
    public static InvalidOperationException BootstrapServersRequired(string transportName)
        => new(Format(KafkaResources.ThrowHelper_BootstrapServersRequired, transportName));

    public static string ConsumerFailedReason(string topic, string group, ErrorCode errorCode)
        => Format(KafkaResources.ThrowHelper_ConsumerFailedReason, topic, group, errorCode);

    public static ObjectDisposedException DispatcherDisposed()
        => new(typeof(KafkaDispatcher).FullName);

    public static InvalidOperationException EnvelopeRequired()
        => new(KafkaResources.ThrowHelper_EnvelopeRequired);

    public static InvalidOperationException ErrorTopicMissing(string topic, string group, string errorTopic)
        => new(Format(KafkaResources.ThrowHelper_ErrorTopicMissing, topic, group, errorTopic));

    public static InvalidOperationException ErrorTopicUnusable(
        string topic,
        string group,
        string errorTopic,
        Exception innerException)
        => new(
            Format(KafkaResources.ThrowHelper_ErrorTopicUnusable, topic, group, errorTopic),
            innerException);

    public static InvalidOperationException InvalidErrorTopicName(
        string topic,
        string group,
        string errorTopic)
        => new(Format(KafkaResources.ThrowHelper_InvalidErrorTopicName, topic, group, errorTopic));

    public static InvalidOperationException InvalidTopicName(string? name)
        => new(Format(KafkaResources.ThrowHelper_InvalidTopicName, name));

    public static ProduceException<byte[]?, byte[]> RecordNotConfirmed(
        Error fatalError,
        string topic,
        Message<byte[]?, byte[]> message)
        => new(
            fatalError,
            new DeliveryResult<byte[]?, byte[]>
            {
                Topic = topic,
                Message = message,
                Status = PersistenceStatus.PossiblyPersisted
            });

    public static string ProducerFailedReason(ErrorCode errorCode)
        => Format(KafkaResources.ThrowHelper_ProducerFailedReason, errorCode);

    public static InvalidOperationException OwnedSettingChanged(string configureMethod, string setting)
        => new(Format(KafkaResources.ThrowHelper_OwnedSettingChanged, configureMethod, setting));

    public static ObjectDisposedException ConsumerClosed()
        => new(typeof(KafkaStreamClient).FullName);

    public static InvalidOperationException StreamEndpointRestarted(string topic, string group)
        => new(Format(KafkaResources.ThrowHelper_StreamEndpointRestarted, topic, group));

    public static InvalidOperationException StreamGroupRequired(string topic)
        => new(Format(KafkaResources.ThrowHelper_StreamGroupRequired, topic));

    public static InvalidOperationException StreamNameRequired()
        => new(KafkaResources.ThrowHelper_StreamNameRequired);

    public static UnreadableMessageException UnreadableRecord(Exception innerException)
        => new(KafkaResources.ThrowHelper_UnreadableRecord, innerException);

    public static InvalidOperationException TopicNameRequired(string? endpointName)
        => new(Format(KafkaResources.ThrowHelper_TopicNameRequired, endpointName));

    private static string Format(string format, params ReadOnlySpan<object?> arguments)
        => string.Format(CultureInfo.CurrentCulture, format, arguments);
}
