using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Mocha;

/// <summary>
/// The released records of one endpoint, as they are configured at the moment.
/// </summary>
internal sealed class StreamReleases : IDisposable
{
    private readonly StreamEndpoint _endpoint;
    private readonly ILogger _logger;
    private readonly Lock _lock = new();
    private readonly HashSet<(string?, string?)> _invalid = [];
    private readonly IDisposable? _subscription;
    private volatile HashSet<(int Partition, long Offset)> _released = [];

    /// <summary>
    /// Reads the configured records and follows their changes.
    /// </summary>
    /// <param name="endpoint">The endpoint whose entries count.</param>
    /// <param name="logger">The logger of the endpoint.</param>
    /// <param name="changed">Called after the configuration has changed.</param>
    public StreamReleases(StreamEndpoint endpoint, ILogger logger, Action changed)
    {
        _endpoint = endpoint;
        _logger = logger;

        if (!endpoint.AcceptsReleases || endpoint.OptionsMonitor is not { } options)
        {
            return;
        }

        _subscription = options.OnChange(
            (_, _) =>
            {
                Read(options);
                changed();
            });
        Read(options);
    }

    public bool Contains(int partition, long offset) => _released.Contains((partition, offset));

    public void Dispose() => _subscription?.Dispose();

    private void Read(IOptionsMonitor<StreamOptions> options)
    {
        // Read under the lock, so that an older configuration never replaces a newer one.
        lock (_lock)
        {
            var released = new HashSet<(int, long)>();

            foreach (var record in options.CurrentValue.ReleasedRecords)
            {
                if (record.Stream != _endpoint.StreamName || record.Group != _endpoint.Group)
                {
                    continue;
                }

                if (int.TryParse(record.Partition, CultureInfo.InvariantCulture, out var partition)
                    && long.TryParse(record.Offset, CultureInfo.InvariantCulture, out var offset))
                {
                    released.Add((partition, offset));
                }
                else if (_invalid.Add((record.Partition, record.Offset)))
                {
                    _logger.InvalidReleasedRecord(
                        _endpoint.StreamName,
                        _endpoint.Group,
                        record.Partition,
                        record.Offset);
                }
            }

            _released = released;
        }
    }
}

internal static partial class StreamReleasesLogs
{
    [LoggerMessage(
        LogLevel.Warning,
        "A released record of '{Stream}' for the group '{Group}' is ignored, because its partition "
        + "'{Partition}' or its offset '{Offset}' is not a number.")]
    public static partial void InvalidReleasedRecord(
        this ILogger logger,
        string stream,
        string group,
        string? partition,
        string? offset);
}
