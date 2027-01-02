using Mocha.EntityFrameworkCore.Postgres.Properties;

namespace Mocha.Scheduling;

internal static class ThrowHelper
{
    public static InvalidOperationException ScheduledEnvelopeUnreadable(Guid id)
        => new(string.Format(SchedulingResources.ScheduledMessageDispatcher_EnvelopeUnreadable, id));

    public static InvalidOperationException ScheduledDestinationUnresolved(
        Guid id,
        string? destinationAddress)
        => new(
            string.Format(
                SchedulingResources.ScheduledMessageDispatcher_DestinationUnresolved,
                destinationAddress,
                id));
}
