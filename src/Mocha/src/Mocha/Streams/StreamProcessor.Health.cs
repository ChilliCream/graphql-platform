using System.Globalization;
using Mocha.Properties;

namespace Mocha;

internal sealed partial class StreamProcessor<TRecord>
{
    // How long a problem that can pass by itself is tolerated.
    private static readonly TimeSpan s_tolerance = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Reports what keeps the endpoint or one of its partitions from making progress. A message names the
    /// type of an exception, never its message.
    /// </summary>
    /// <param name="context">The context that collects the problems.</param>
    /// <param name="name">The name of the endpoint, to which the number of a partition is added.</param>
    public void CheckHealth(MessageBusHealthContext context, string name)
    {
        if (HasLasted(Volatile.Read(ref _polledAt)))
        {
            context.ReportUnhealthy(
                name,
                Format(
                    MochaResources.StreamProcessor_CheckHealth_NotPolling,
                    _endpoint.StreamName,
                    _endpoint.Group));
        }
        else if (_commitFailure is { } failure && HasLasted(Volatile.Read(ref _uncommittedSince)))
        {
            context.ReportUnhealthy(
                name,
                Format(
                    MochaResources.StreamProcessor_CheckHealth_CommitsFail,
                    _endpoint.StreamName,
                    _endpoint.Group,
                    GetTypeName(failure)));
        }

        foreach (var (partition, status) in GetPartitions())
        {
            if (Diagnose(partition, status) is { } reason)
            {
                context.ReportUnhealthy(
                    string.Create(CultureInfo.InvariantCulture, $"{name}/{partition}"),
                    reason);
            }
        }
    }

    // One reason for each partition, the most specific first.
    private string? Diagnose(int partition, in StreamPartitionStatus status)
    {
        var (format, failure) = status switch
        {
            { IsHeldByEarlierHandler: true }
                => (MochaResources.StreamProcessor_CheckHealth_EarlierHandler, null),
            { LookupFailure: { } lookup }
                => (MochaResources.StreamProcessor_CheckHealth_StartUnknown, lookup),
            { IsStalled: true }
                => (MochaResources.StreamProcessor_CheckHealth_PositionOutOfRange, null),
            { ReadFailure: { } read }
                => (MochaResources.StreamProcessor_CheckHealth_DataUnreadable, read),
            { CopyFailure: { } copy }
                => (MochaResources.StreamProcessor_CheckHealth_CopyFailed, copy),
            { BlockedSince: { } blocked, Failure: { } cause } when HasLasted(blocked)
                => (MochaResources.StreamProcessor_CheckHealth_Blocked, cause),
            { EndUnknownSince: { } asked } when HasLasted(asked)
                => (MochaResources.StreamProcessor_CheckHealth_EndUnknown, null),
            { UnreadSince: { } unread, IsPaused: false } when HasLasted(unread)
                => (MochaResources.StreamProcessor_CheckHealth_NoProgress, null),
            _ => (null, null)
        };

        return format is null
            ? null
            : Format(
                format,
                _endpoint.StreamName,
                _endpoint.Group,
                partition,
                status.Offset,
                failure is null ? null : GetTypeName(failure));
    }

    private bool HasLasted(long since) => since != 0 && _timeProvider.GetElapsedTime(since) > s_tolerance;

    // Without the type arguments, whose names carry the assemblies.
    private static string GetTypeName(Exception exception)
    {
        var name = exception.GetType().FullName ?? exception.GetType().Name;
        var arguments = name.IndexOf('`');

        return arguments < 0 ? name : name[..arguments];
    }

    private static string Format(string format, params ReadOnlySpan<object?> arguments)
        => string.Format(CultureInfo.InvariantCulture, format, arguments);
}
