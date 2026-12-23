using Microsoft.Extensions.Logging;

namespace Mocha.EntityFrameworkCore;

internal static partial class Logs
{
    [LoggerMessage(
        1,
        LogLevel.Warning,
        "The outbox messages of a committed transaction could not be sent right after the commit. The outbox processor sends them.")]
    public static partial void OutboxSendAfterCommitFailed(this ILogger logger, Exception exception);
}
