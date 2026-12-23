using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;

namespace Mocha.Scheduling;

internal static class SchedulingDispatchContextExtensions
{
    /// <summary>
    /// Gets the scheduled message store registered for the transport of the dispatch.
    /// </summary>
    /// <exception cref="NotSupportedException">No store is registered for the transport.</exception>
    public static IScheduledMessageStore GetScheduledMessageStore(this IDispatchContext context)
    {
        var resolver = context.Services.GetRequiredService<ScheduledMessageStoreResolver>();

        if (!resolver.TryResolve(context, out var store))
        {
            throw ThrowHelper.ScheduledDispatchUnsupported(context.Transport.GetType());
        }

        return store;
    }
}
