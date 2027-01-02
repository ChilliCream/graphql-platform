using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mocha.Middlewares;

namespace Mocha;

/// <summary>
/// A receive endpoint that reads a partitioned stream. A record is not settled on its own: the endpoint
/// stores one position per partition for its group.
/// </summary>
internal abstract class StreamEndpoint(MessagingTransport transport) : ReceiveEndpoint(transport)
{
    // The size of the consumer column of the inbox.
    private const int MaxInboxKeyLength = 512;

    private readonly ConcurrentDictionary<string, string> _inboxKeys = new(StringComparer.Ordinal);
    private ImmutableArray<ExceptionPolicyRule> _exceptionPolicyRules = [];
    private long _passedOver;

    public string StreamName { get; private set; } = null!;

    public string Group { get; private set; } = null!;

    public StreamPosition? StartFrom { get; private set; }

    /// <summary>
    /// The number of partitions of this endpoint that are handled at the same time.
    /// </summary>
    public int MaxConcurrency { get; private set; }

    /// <summary>
    /// The number of records that no handler took.
    /// </summary>
    public long PassedOver => Interlocked.Read(ref _passedOver);

    protected ILogger Logger { get; private set; } = null!;

    private protected override bool HandsBackExceptions => true;

    public void RecordPassedOver() => Interlocked.Increment(ref _passedOver);

    /// <summary>
    /// The name under which the inbox records what a consumer of this endpoint has processed. Another
    /// group processes the same messages again.
    /// </summary>
    public string GetInboxConsumerKey(string consumerType)
        => _inboxKeys.GetOrAdd(
            consumerType,
            static (type, endpoint) =>
            {
                var key = $"{type}|{endpoint.Transport.Name}|{endpoint.StreamName}|{endpoint.Group}";

                if (key.Length <= MaxInboxKeyLength)
                {
                    return key;
                }

                var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

                return $"{key.AsSpan(0, MaxInboxKeyLength - hash.Length - 1)}|{hash}";
            },
            this);

    protected override void OnInitialize(
        IMessagingConfigurationContext context,
        ReceiveEndpointConfiguration configuration)
    {
        var stream = (StreamEndpointConfiguration)configuration;

        StreamName = stream.StreamName;
        Group = stream.Group;
        StartFrom = stream.StartFrom;
        MaxConcurrency = stream.MaxConcurrency ?? ReceiveEndpointConfiguration.Defaults.MaxConcurrency;
    }

    protected override void OnComplete(
        IMessagingConfigurationContext context,
        ReceiveEndpointConfiguration configuration)
    {
        // The processor and the client of the transport log on threads that must not end.
        Logger = new NonThrowingLogger(context.Services.GetRequiredService<ILogger<StreamEndpoint>>());

        var policy = ExceptionPolicyResolver.Resolve(context.Services, this);
        _exceptionPolicyRules = policy?.Rules.ToImmutableArray() ?? [];

        if (_exceptionPolicyRules.Any(static rule => rule.Redelivery is { Enabled: true }))
        {
            Logger.RedeliveryIgnored(StreamName, Group);
        }
    }

    /// <summary>
    /// Whether the exception policy discards a failure that the pipeline did not handle.
    /// </summary>
    private protected bool IsDiscarded(Exception exception)
        => ExceptionPolicyMatcher.Match(_exceptionPolicyRules, exception) is
        {
            Terminal: TerminalAction.Discard
        };
}

/// <summary>
/// A stream endpoint of a transport whose records are of type <typeparamref name="TRecord"/>.
/// </summary>
internal abstract class StreamEndpoint<TRecord>(MessagingTransport transport) : StreamEndpoint(transport)
{
    /// <summary>
    /// Fills the receive context from a record. The record must not change, because it can run again.
    /// </summary>
    protected abstract void ConfigureContext(ReceiveContext context, TRecord record);

    /// <summary>
    /// Runs a record through the receive pipeline. The record is finished when this completes, and is not
    /// when it throws.
    /// </summary>
    protected async ValueTask ProcessAsync(TRecord record, CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteAsync(
                    static (context, state) => state.Endpoint.ConfigureContext(context, state.Record),
                    (Endpoint: this, Record: record),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsDiscarded(ex))
        {
            Logger.RecordDiscarded(ex, StreamName, Group);
        }
    }
}

internal static partial class StreamEndpointLogs
{
    [LoggerMessage(
        LogLevel.Warning,
        "The stream endpoint of '{Stream}' for the group '{Group}' ignores delayed redelivery. A record "
        + "that fails after its retries blocks its partition.")]
    public static partial void RedeliveryIgnored(this ILogger logger, string stream, string group);

    [LoggerMessage(
        LogLevel.Warning,
        "A record of '{Stream}' was discarded for the group '{Group}' by the exception policy.")]
    public static partial void RecordDiscarded(
        this ILogger logger,
        Exception exception,
        string stream,
        string group);
}
