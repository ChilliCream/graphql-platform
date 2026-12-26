using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace Mocha;

/// <summary>
/// A started stream endpoint whose partitions are measured.
/// </summary>
internal interface IObservedStream
{
    StreamEndpoint Endpoint { get; }

    TimeProvider TimeProvider { get; }

    IEnumerable<(int Partition, StreamPartitionStatus Status)> GetPartitions();
}

/// <summary>
/// The metrics of the stream endpoints. An instrument cannot be removed from a meter, so the gauges are
/// created once and read the endpoints that run at the moment.
/// </summary>
internal static class StreamMetrics
{
    private static readonly ConcurrentDictionary<IObservedStream, bool> s_streams = new();
    private static readonly Counter<long> s_passedOver;
    private static readonly Counter<long> s_deadLettered;

    static StreamMetrics()
    {
        var meter = OpenTelemetry.Meter;

        s_passedOver = meter.CreateCounter<long>(
            "messaging.stream.passed_over.messages",
            "{message}",
            "The number of records that no handler took.");
        s_deadLettered = meter.CreateCounter<long>(
            "messaging.stream.dead_lettered.messages",
            "{message}",
            "The number of confirmed dead-letter copies.");
        meter.CreateObservableGauge(
            "messaging.stream.lag",
            static () => Observe<long>(
                static (status, _) => status is { Position: { } position, End: { } end }
                    ? Math.Max(0, end - position)
                    : null),
            "{message}",
            "The offsets between the position of the group and the end of the partition.");
        meter.CreateObservableGauge(
            "messaging.stream.partition.blocked",
            static () => Observe<int>(static (status, _) => status.Failure is null ? 0 : 1),
            "{partition}",
            "Whether a failed record blocks the partition.");
        meter.CreateObservableGauge(
            "messaging.stream.oldest_unfinished.age",
            static () => Observe<double>(
                static (status, now) => status.Timestamp is { } timestamp
                    ? Math.Max(0, now - timestamp) / 1000d
                    : null),
            "s",
            "The age of the first unfinished record.");
    }

    public static void Add(IObservedStream stream) => s_streams[stream] = true;

    public static void Remove(IObservedStream stream) => s_streams.TryRemove(stream, out _);

    public static void RecordPassedOver(StreamEndpoint endpoint, int partition)
        => Count(s_passedOver, endpoint, partition);

    public static void RecordDeadLettered(StreamEndpoint endpoint, int partition)
        => Count(s_deadLettered, endpoint, partition);

    private static void Count(Counter<long> counter, StreamEndpoint endpoint, int partition)
    {
        try
        {
            counter.Add(1, endpoint.CreateMetricTags(partition));
        }
        catch
        {
            // A listener is user code. When it throws, the record must not fail or be copied again.
        }
    }

    private static List<Measurement<T>> Observe<T>(Func<StreamPartitionStatus, long, T?> measure)
        where T : struct
    {
        var measurements = new List<Measurement<T>>();

        foreach (var (stream, _) in s_streams)
        {
            var now = stream.TimeProvider.GetUtcNow().ToUnixTimeMilliseconds();

            foreach (var (partition, status) in stream.GetPartitions())
            {
                if (measure(status, now) is { } value)
                {
                    measurements.Add(new Measurement<T>(value, stream.Endpoint.CreateMetricTags(partition)));
                }
            }
        }

        return measurements;
    }
}
