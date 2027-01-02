using Confluent.Kafka;
using Microsoft.Extensions.Logging;

namespace Mocha.Transport.Kafka;

internal static partial class KafkaClientLogger
{
    public static void ClientLog(this ILogger logger, LogMessage message)
    {
        var level = message.Level switch
        {
            SyslogLevel.Emergency or SyslogLevel.Alert or SyslogLevel.Critical => LogLevel.Critical,
            SyslogLevel.Error => LogLevel.Error,
            SyslogLevel.Warning or SyslogLevel.Notice => LogLevel.Warning,
            SyslogLevel.Info => LogLevel.Information,
            _ => LogLevel.Debug
        };

        logger.ClientLogged(level, message.Name, message.Facility, message.Message);
    }

    public static void ClientError(this ILogger logger, Error error)
    {
        // The client recovers from an error that is not fatal by itself.
        var level = error.IsFatal ? LogLevel.Error : LogLevel.Warning;

        logger.ClientErrored(level, error.Code, error.Reason);
    }

    [LoggerMessage(LogLevel.Warning, "The Kafka producer is created again in {Pause} after a fatal error.")]
    public static partial void ProducerCreationScheduled(this ILogger logger, TimeSpan pause);

    [LoggerMessage(LogLevel.Error, "The Kafka producer cannot be created.")]
    public static partial void ProducerCreationFailed(this ILogger logger, Exception exception);

    [LoggerMessage(Message = "Kafka client '{ClientName}' {Facility}: {ClientMessage}")]
    private static partial void ClientLogged(
        this ILogger logger,
        LogLevel level,
        string clientName,
        string facility,
        string clientMessage);

    [LoggerMessage(Message = "Kafka client error {ErrorCode}: {Reason}")]
    private static partial void ClientErrored(this ILogger logger, LogLevel level, ErrorCode errorCode, string reason);
}
