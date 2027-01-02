using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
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
    private IMessageTypeRegistry _messageTypes = null!;

    // The tombstone types that the handlers of the endpoint take, by the identity of the deleted type.
    private FrozenDictionary<string, MessageType> _tombstones = null!;
    private (MessageType MessageType, BatchConsumer Consumer)[] _batchRoutes = [];
    private long _passedOver;

    public string StreamName { get; private set; } = null!;

    public string Group { get; private set; } = null!;

    public StreamPosition? StartFrom { get; private set; }

    /// <summary>
    /// The message type of a record that names none, or <c>null</c> when such a record is passed
    /// over.
    /// </summary>
    public MessageType? DefaultMessageType { get; private set; }

    /// <summary>
    /// Whether a handler of the endpoint takes a tombstone.
    /// </summary>
    public bool HandlesTombstones => _tombstones.Count > 0;

    /// <summary>
    /// Whether a handler of the endpoint takes batches.
    /// </summary>
    public bool HasBatchHandlers => _batchRoutes.Length > 0;

    /// <summary>
    /// The number of partitions of this endpoint that are handled at the same time.
    /// </summary>
    public int MaxConcurrency { get; private set; }

    /// <summary>
    /// The number of records that no handler took.
    /// </summary>
    public long PassedOver => Interlocked.Read(ref _passedOver);

    /// <summary>
    /// Whether a record that still fails after its retries is dead-lettered instead of blocking.
    /// </summary>
    public bool DeadLettersOnFailure { get; private set; }

    /// <summary>
    /// Whether the configuration can dead-letter a record, so that the endpoint needs its error topic. A
    /// release can dead-letter a record of any endpoint.
    /// </summary>
    public bool NeedsDeadLetters
        => DeadLettersOnFailure
            || _exceptionPolicyRules.Any(static rule => rule.Terminal is TerminalAction.DeadLetter);

    /// <summary>
    /// Whether an operator can release a record. An endpoint that cannot write a dead-letter copy
    /// at all ignores releases.
    /// </summary>
    public virtual bool AcceptsReleases => true;

    /// <summary>
    /// The name of the broker in traces and metrics.
    /// </summary>
    public abstract string MessagingSystem { get; }

    /// <summary>
    /// The name of the trace tag of the offset of a record.
    /// </summary>
    public string OffsetTagName { get; private set; } = null!;

    /// <summary>
    /// The settings that an operator changes while the endpoint runs, or <c>null</c> when the application
    /// has no options.
    /// </summary>
    public IOptionsMonitor<StreamOptions>? OptionsMonitor { get; private set; }

    protected ILogger Logger { get; private set; } = null!;

    private protected override bool HandsBackExceptions => true;

    public void RecordPassedOver(int partition)
    {
        Interlocked.Increment(ref _passedOver);
        StreamMetrics.RecordPassedOver(this, partition);
    }

    /// <summary>
    /// Creates the tags of the metrics of a partition.
    /// </summary>
    public TagList CreateMetricTags(int partition)
        => new()
        {
            { SemanticConventions.MessagingSystem, MessagingSystem },
            { SemanticConventions.MessagingDestinationName, StreamName },
            { SemanticConventions.MessagingConsumerGroupName, Group },
            {
                SemanticConventions.MessagingDestinationPartitionId,
                partition.ToString(CultureInfo.InvariantCulture)
            }
        };

    /// <summary>
    /// Whether a rule of the exception policy dead-letters a failure.
    /// </summary>
    public bool IsDeadLettered(Exception exception)
        => IsEndedBy(TerminalAction.DeadLetter, exception);

    /// <summary>
    /// The message type of a record from the types that it names, or <c>null</c> when the endpoint
    /// does not know it. A tombstone gets the tombstone type of the first named type that is taken.
    /// </summary>
    public MessageType? ResolveMessageType(
        string? identity,
        ImmutableArray<string>? enclosedIdentities,
        bool isTombstone)
    {
        var enclosed = enclosedIdentities ?? [];

        if (string.IsNullOrEmpty(identity)
            && (enclosed.IsDefaultOrEmpty || enclosed.All(string.IsNullOrEmpty)))
        {
            if (DefaultMessageType is not { } defaultType)
            {
                return null;
            }

            identity = defaultType.Identity;
            enclosed = defaultType.EnclosedMessageIdentities;
        }

        var messageType = FindMessageType(identity, isTombstone);

        if (messageType is null && !enclosed.IsDefaultOrEmpty)
        {
            foreach (var enclosedIdentity in enclosed)
            {
                messageType = FindMessageType(enclosedIdentity, isTombstone);

                if (messageType is not null)
                {
                    break;
                }
            }
        }

        return messageType;
    }

    /// <summary>
    /// The batch handler that takes a message type, or <c>null</c> when none does.
    /// </summary>
    public BatchConsumer? FindBatchConsumer(MessageType messageType)
    {
        foreach (var (handled, consumer) in _batchRoutes)
        {
            if (handled == messageType || messageType.EnclosedMessageTypes.Contains(handled))
            {
                return consumer;
            }
        }

        return null;
    }

    /// <summary>
    /// The message type that a record with the identity has, or <c>null</c> when the endpoint does
    /// not know the identity.
    /// </summary>
    protected MessageType? FindMessageType(string? identity, bool isTombstone)
    {
        if (string.IsNullOrEmpty(identity))
        {
            return null;
        }

        if (isTombstone)
        {
            return _tombstones.GetValueOrDefault(identity);
        }

        // A record with a value must not run the handler of a delete.
        return _messageTypes.GetMessageType(identity) is { TombstoneOf: null } messageType
            ? messageType
            : null;
    }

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
        DefaultMessageType = stream.DefaultMessageType is { } defaultType
            ? MessageType.Declare(context, defaultType)
            : null;
        MaxConcurrency = stream.MaxConcurrency ?? ReceiveEndpointConfiguration.Defaults.MaxConcurrency;
        DeadLettersOnFailure = stream.DeadLettersOnFailure;
    }

    protected override void OnComplete(
        IMessagingConfigurationContext context,
        ReceiveEndpointConfiguration configuration)
    {
        // The processor and the client of the transport log on threads that must not end.
        Logger = new NonThrowingLogger(context.Services.GetRequiredService<ILogger<StreamEndpoint>>());
        OffsetTagName = $"messaging.{MessagingSystem}.offset";
        OptionsMonitor = context.Services.GetApplicationServices().GetService<IOptionsMonitor<StreamOptions>>();
        _messageTypes = context.Messages;
        var routes = context.Router.GetInboundByEndpoint(this);
        _batchRoutes =
        [
            .. from route in routes
               where route.MessageType is not null && route.Consumer is BatchConsumer
               select (route.MessageType!, (BatchConsumer)route.Consumer!)
        ];
        _tombstones = routes
            .Select(static route => route.MessageType)
            .OfType<MessageType>()
            .Where(static type => type.TombstoneOf is not null)
            .Distinct()
            .ToFrozenDictionary(static type => type.TombstoneOf!.Identity, StringComparer.Ordinal);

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
        => IsEndedBy(TerminalAction.Discard, exception);

    private bool IsEndedBy(TerminalAction action, Exception exception)
    {
        try
        {
            return ExceptionPolicyMatcher.Match(_exceptionPolicyRules, exception)?.Terminal == action;
        }
        catch (Exception)
        {
            // A predicate of a rule is user code. When it throws, no rule ends the record.
            return false;
        }
    }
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
    /// Whether the record says that its key was deleted.
    /// </summary>
    protected abstract bool IsTombstone(TRecord record);

    /// <summary>
    /// The message type that a record has when it runs, or <c>null</c> when the endpoint does not
    /// know it.
    /// </summary>
    /// <exception cref="Exception">A header that names a type cannot be read.</exception>
    public abstract MessageType? ResolveMessageType(TRecord record);

    /// <summary>
    /// The batch handler that is expected to take a record, or <c>null</c> when the record runs on
    /// its own. A receive middleware can send the record to another handler.
    /// </summary>
    public BatchConsumer? PlanBatch(TRecord record)
    {
        // Resolving the type reads headers, which only an endpoint with a batch handler pays for.
        if (!HasBatchHandlers)
        {
            return null;
        }

        MessageType? messageType;

        try
        {
            messageType = ResolveMessageType(record);
        }
        catch (Exception)
        {
            // The pipeline fails on the same header and reports the record as unreadable.
            return null;
        }

        return messageType is null ? null : FindBatchConsumer(messageType);
    }

    /// <summary>
    /// Runs a record through the receive pipeline, on its own or as part of a batch. A record that
    /// runs on its own is finished when this completes, and is not when it throws. Returns whether
    /// a handler has handled it, which the batch tells for its records.
    /// </summary>
    protected async ValueTask<bool> ProcessAsync(
        TRecord record,
        StreamBatch? batch,
        CancellationToken cancellationToken)
    {
        var run = new Run(this, record) { Batch = batch };

        try
        {
            await ExecuteAsync(
                    static (context, run) =>
                    {
                        run.Endpoint.ConfigureContext(context, run.Record);
                        run.IsTombstone = run.Endpoint.IsTombstone(run.Record);
                        context.Features.GetOrSet<StreamRecordFeature>().Run = run;
                    },
                    run,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested
            && run.Batch is not { RunsAgain: true }
            && IsDiscarded(ex))
        {
            Logger.RecordDiscarded(ex, StreamName, Group);
            return false;
        }

        return run.IsHandled;
    }

    private sealed class Run(StreamEndpoint<TRecord> endpoint, TRecord record) : StreamRecordRun
    {
        public StreamEndpoint<TRecord> Endpoint => endpoint;

        public TRecord Record => record;
    }
}

/// <summary>
/// One run of a handler on a stream, of one record or of a batch.
/// </summary>
internal class StreamHandlerRun
{
    /// <summary>
    /// Whether the handler has handled what it was given, and the policy has not discarded it.
    /// </summary>
    public bool IsHandled { get; set; }

    /// <summary>
    /// The run of the handler that consumes the context, or <c>null</c> when it is not one of a
    /// stream.
    /// </summary>
    public static StreamHandlerRun? Find(IConsumeContext context)
        => context.Features.Get<StreamRecordFeature>()?.Run
            ?? context.Features.Get<StreamHandlerRun>();
}

/// <summary>
/// One run of a record through the receive pipeline.
/// </summary>
internal class StreamRecordRun : StreamHandlerRun
{
    /// <summary>
    /// Whether the record says that its key was deleted.
    /// </summary>
    public bool IsTombstone { get; set; }

    /// <summary>
    /// The batch that the record was planned for, or <c>null</c> when it runs on its own.
    /// </summary>
    public StreamBatch? Batch { get; set; }

    /// <summary>
    /// Whether the pipeline has arrived at a handler, after which its batch no longer waits for it.
    /// </summary>
    public bool HasArrived { get; set; }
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
