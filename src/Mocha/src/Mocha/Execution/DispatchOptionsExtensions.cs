using Mocha.Middlewares;

namespace Mocha;

/// <summary>
/// Copies dispatch options onto a dispatch context.
/// </summary>
internal static class DispatchOptionsExtensions
{
    /// <summary>
    /// Copies the headers, fault address, scheduled time, and expiration of the options onto the context.
    /// </summary>
    public static void Apply(this IDispatchContext context, PublishOptions options)
    {
        context.AddHeaders(options.Headers);
        context.FaultAddress = options.FaultEndpoint;
        context.ScheduledTime = options.ScheduledTime;
        context.DeliverBy = options.ExpirationTime;
    }

    /// <summary>
    /// Copies the headers, reply and fault addresses, scheduled time, and expiration of the options onto the
    /// context. <see cref="SendOptions.Endpoint"/> is not applied.
    /// </summary>
    public static void Apply(this IDispatchContext context, SendOptions options)
    {
        context.AddHeaders(options.Headers);
        context.ResponseAddress = options.ReplyEndpoint;
        context.FaultAddress = options.FaultEndpoint;
        context.ScheduledTime = options.ScheduledTime;
        context.DeliverBy = options.ExpirationTime;
    }

    /// <summary>
    /// Sets each of the headers on the context. A <c>null</c> dictionary sets nothing.
    /// </summary>
    public static void AddHeaders(this IDispatchContext context, Dictionary<string, object?>? headers)
    {
        if (headers is null)
        {
            return;
        }

        foreach (var header in headers)
        {
            context.Headers.Set(header.Key, header.Value);
        }
    }
}
