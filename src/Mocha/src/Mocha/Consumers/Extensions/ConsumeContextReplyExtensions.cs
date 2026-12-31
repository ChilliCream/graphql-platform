using Mocha.Events;

namespace Mocha;

/// <summary>
/// Answers the message that a consumer handles.
/// </summary>
public static class ConsumeContextReplyExtensions
{
    /// <summary>
    /// Sends <paramref name="response"/> to the response address of the message, with its
    /// correlation ID and headers. Returns <c>false</c> when the message has no response address.
    /// </summary>
    /// <param name="context">The context of the message that is answered.</param>
    /// <param name="response">The response to send.</param>
    public static async ValueTask<bool> TryReplyAsync(this IConsumeContext context, object response)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(response);

        if (!context.TryCreateResponseOptions(out var options))
        {
            return false;
        }

        await context
            .GetBus()
            .ReplyAsync(response, options, context.CancellationToken)
            .ConfigureAwait(false);

        return true;
    }

    /// <summary>
    /// Sends an <see cref="AcknowledgedEvent"/> to the response address of the message. Returns
    /// <c>false</c> when the message has no response address or no correlation ID.
    /// </summary>
    /// <param name="context">The context of the message that is acknowledged.</param>
    public static async ValueTask<bool> TryAcknowledgeAsync(this IConsumeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!context.TryCreateResponseOptions(out var options) || options.CorrelationId is null)
        {
            return false;
        }

        var response = new AcknowledgedEvent(options.CorrelationId, context.MessageId);

        await context
            .GetBus()
            .ReplyAsync(response, options, context.CancellationToken)
            .ConfigureAwait(false);

        return true;
    }
}
