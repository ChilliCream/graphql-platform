using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Consumer;

namespace HotChocolate.Fusion.Subscriptions.AzureEventHubs;

internal sealed class AzureEventHubsEventStreamBroker(AzureEventHubsEventStreamOptions options)
    : IEventStreamBroker
{
    private static readonly TimeSpan s_metadataRetryDelay = TimeSpan.FromMilliseconds(25);

    private readonly List<EventHubsSubscription> _subscriptions = [];
    private bool _disposed;

    public IAsyncEnumerable<EventMessage> SubscribeAsync(
        ISubscriptionFieldContext context,
        string[] topics,
        string? cursor,
        CancellationToken cancellationToken)
    {
        var resumeState = ValidateRequest(context, topics, cursor);

        return ReadSubscriptionAsync(
            topics,
            resumeState,
            context.RequiresCursor,
            cancellationToken);
    }

    public ValueTask<IEventStreamSubscription> StartSubscriptionAsync(
        ISubscriptionFieldContext context,
        string[] topics,
        string? cursor,
        CancellationToken cancellationToken)
    {
        var resumeState = ValidateRequest(context, topics, cursor);

        return StartAsync(topics, resumeState, context.RequiresCursor, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        EventHubsSubscription[] subscriptions;

        lock (_subscriptions)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            subscriptions = [.. _subscriptions];
            _subscriptions.Clear();
        }

        for (var i = 0; i < subscriptions.Length; i++)
        {
            subscriptions[i].Cancel();
        }

        ExceptionDispatchInfo? failure = null;

        for (var i = 0; i < subscriptions.Length; i++)
        {
            try
            {
                await subscriptions[i].DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure ??= ExceptionDispatchInfo.Capture(ex);
            }
        }

        failure?.Throw();
    }

    private async IAsyncEnumerable<EventMessage> ReadSubscriptionAsync(
        string[] topics,
        AzureEventHubsResumeState? resumeState,
        bool requiresCursor,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        IEventStreamSubscription? subscription = null;

        try
        {
            subscription = await StartAsync(
                topics,
                resumeState,
                requiresCursor,
                cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested
            || _disposed)
        {
            // A subscription cancelled before it is established ends the stream.
        }

        if (subscription is null)
        {
            yield break;
        }

        await using (subscription.ConfigureAwait(false))
        {
            await foreach (var message in subscription
                .ReadEventsAsync(cancellationToken)
                .ConfigureAwait(false))
            {
                yield return message;
            }
        }
    }

    private async ValueTask<IEventStreamSubscription> StartAsync(
        string[] topics,
        AzureEventHubsResumeState? resumeState,
        bool requiresCursor,
        CancellationToken cancellationToken)
    {
        var session = new SubscriptionSession(cancellationToken);
        EventHubsSubscription subscription = !requiresCursor && resumeState is null
            ? new PassthroughSubscription(this, options, session, topics)
            : new TrackedSubscription(this, options, session, topics, resumeState, requiresCursor);

        try
        {
            AddSubscription(subscription);
            await subscription.StartAsync().ConfigureAwait(false);

            return subscription;
        }
        catch
        {
            try
            {
                await subscription.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // The start failure is the error to report, not a failure of its teardown.
            }

            throw;
        }
    }

    private AzureEventHubsResumeState? ValidateRequest(
        ISubscriptionFieldContext context,
        string[] topics,
        string? cursor)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(topics);
        ArgumentOutOfRangeException.ThrowIfZero(topics.Length);

        for (var i = 0; i < topics.Length; i++)
        {
            ArgumentException.ThrowIfNullOrEmpty(topics[i]);
        }

        if (!string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            var properties = EventHubsConnectionStringProperties.Parse(options.ConnectionString);

            if (!string.IsNullOrEmpty(properties.EventHubName) && topics.Length > 1)
            {
                throw new InvalidOperationException(
                    "The entity-scoped Event Hubs connection string cannot be used with multiple topics.");
            }
        }

        return string.IsNullOrEmpty(cursor)
            ? null
            : AzureEventHubsCompositeCursorFormatter.Parse(cursor, topics);
    }

    private async Task RunAggregatorAsync(
        Dictionary<HubPartition, long> cursorMap,
        bool emitCursor,
        IReadOnlyDictionary<string, EventHubConsumerClient> clients,
        ChannelWriter<EventMessage> outputWriter,
        ChannelReader<AggregatorItem> internalReader,
        ChannelWriter<AggregatorItem> internalWriter,
        SubscriptionSession session)
    {
        var startedPartitions = new HashSet<HubPartition>(cursorMap.Keys);

        try
        {
            while (await internalReader.WaitToReadAsync(session.Token).ConfigureAwait(false))
            {
                while (internalReader.TryRead(out var item))
                {
                    if (session.Token.IsCancellationRequested)
                    {
                        DisposeAggregatorItem(item);
                        return;
                    }

                    if (item is PartitionDiscoveredItem discovered)
                    {
                        if (TryFoldDiscoveredPartition(
                                cursorMap,
                                startedPartitions,
                                discovered.Hub,
                                discovered.PartitionId,
                                discovered.Baseline))
                        {
                            var pumpTask = StartPartitionPump(
                                discovered.Hub,
                                discovered.PartitionId,
                                ResolveStartPosition(discovered.IsEmpty, discovered.Baseline),
                                clients,
                                internalWriter,
                                outputWriter,
                                session);
                            session.RegisterPumpTask(pumpTask);
                        }

                        continue;
                    }

                    var eventItem = (PartitionEventItem)item;

                    try
                    {
                        var outcome = await EmitAsync(
                            outputWriter,
                            cursorMap,
                            emitCursor,
                            eventItem.Hub,
                            eventItem.PartitionId,
                            eventItem.SequenceNumber,
                            eventItem.BodyOwner.Memory[..eventItem.BodyLength],
                            session.Token)
                            .ConfigureAwait(false);

                        if (outcome is WriteOutcome.Closed)
                        {
                            session.Cancel();
                            return;
                        }
                    }
                    finally
                    {
                        eventItem.BodyOwner.Dispose();
                    }
                }
            }
        }
        catch (OperationCanceledException) when (session.Token.IsCancellationRequested)
        {
            // The session was cancelled (unsubscribe or broker teardown). This is an
            // orderly shutdown, not a failure, so the aggregator exits quietly.
        }
        catch (ChannelClosedException)
        {
            // A channel was completed by another task (for example, a pump or the
            // discovery loop faulted and completed the output writer). That task has
            // already propagated the fault to the consumer, so there is nothing left
            // to report here.
        }
        catch (Exception ex)
        {
            outputWriter.TryComplete(ex);
            session.Cancel();
        }
    }

    internal static bool TryFoldDiscoveredPartition(
        Dictionary<HubPartition, long> cursorMap,
        HashSet<HubPartition> startedPartitions,
        string hub,
        string partitionId,
        long baseline)
    {
        var key = new HubPartition(hub, partitionId);

        if (!startedPartitions.Add(key))
        {
            return false;
        }

        cursorMap[key] = baseline;
        return true;
    }

    private Task RunDiscoveryAsync(
        string[] hubs,
        IPartitionIdsSource idsSource,
        IPartitionPropertiesSource propertiesSource,
        Dictionary<string, HashSet<string>> knownIds,
        ChannelWriter<AggregatorItem> internalWriter,
        ChannelWriter<EventMessage> outputWriter,
        SubscriptionSession session)
        => Task.Run(async () =>
        {
            try
            {
                while (!session.Token.IsCancellationRequested)
                {
                    await Task.Delay(options.PartitionDiscoveryInterval, session.Token)
                        .ConfigureAwait(false);

                    var fault = await RunDiscoveryTickAsync(
                        hubs,
                        idsSource,
                        propertiesSource,
                        knownIds,
                        internalWriter,
                        session.Token)
                        .ConfigureAwait(false);

                    if (fault is not null)
                    {
                        outputWriter.TryComplete(fault);
                        session.Cancel();
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (session.Token.IsCancellationRequested)
            {
                // The session was cancelled; discovery stops as part of orderly shutdown.
            }
            catch (ChannelClosedException)
            {
                // A channel was completed by another task which already reported the reason.
            }
            catch (Exception ex)
            {
                outputWriter.TryComplete(ex);
                session.Cancel();
            }
        }, CancellationToken.None);

    private Task StartPartitionPump(
        string hub,
        string partitionId,
        EventPosition startPosition,
        IReadOnlyDictionary<string, EventHubConsumerClient> clients,
        ChannelWriter<AggregatorItem> internalWriter,
        ChannelWriter<EventMessage> outputWriter,
        SubscriptionSession session)
        => Task.Run(
            () => PumpPartitionAsync(
                hub,
                partitionId,
                startPosition,
                clients,
                internalWriter,
                outputWriter,
                session),
            CancellationToken.None);

    internal static async Task<InvalidOperationException?> RunDiscoveryTickAsync(
        string[] hubs,
        IPartitionIdsSource idsSource,
        IPartitionPropertiesSource propertiesSource,
        Dictionary<string, HashSet<string>> knownIds,
        ChannelWriter<AggregatorItem> internalWriter,
        CancellationToken cancellationToken)
    {
        for (var i = 0; i < hubs.Length; i++)
        {
            var hub = hubs[i];
            string[] liveIds;

            try
            {
                liveIds = await idsSource.GetPartitionIdsAsync(hub, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (IsDiscoveryTransientException(ex))
            {
                continue;
            }

            var known = knownIds[hub];
            var liveSet = new HashSet<string>(liveIds, StringComparer.Ordinal);

            foreach (var knownId in known)
            {
                if (!liveSet.Contains(knownId))
                {
                    return new InvalidOperationException(
                        "Event Hub re-created mid-subscription; lossless resume can no longer be guaranteed.");
                }
            }

            for (var partitionIndex = 0; partitionIndex < liveIds.Length; partitionIndex++)
            {
                var partitionId = liveIds[partitionIndex];

                if (known.Contains(partitionId))
                {
                    continue;
                }

                PartitionProperties properties;

                try
                {
                    properties = await propertiesSource.GetPartitionPropertiesAsync(
                        hub,
                        partitionId,
                        cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (IsDiscoveryTransientException(ex))
                {
                    continue;
                }

                var baseline = Math.Max(properties.BeginningSequenceNumber, 0);
                known.Add(partitionId);
                await internalWriter.WriteAsync(
                    new PartitionDiscoveredItem(hub, partitionId, baseline, properties.IsEmpty),
                    cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        return null;
    }

    private async Task PumpPartitionAsync(
        string hub,
        string partitionId,
        EventPosition startPosition,
        IReadOnlyDictionary<string, EventHubConsumerClient> clients,
        ChannelWriter<AggregatorItem> internalWriter,
        ChannelWriter<EventMessage> outputWriter,
        SubscriptionSession session)
    {
        try
        {
            await foreach (var partitionEvent in clients[hub]
                .ReadEventsFromPartitionAsync(
                    partitionId,
                    startPosition,
                    CreateReadOptions(),
                    session.Token)
                .ConfigureAwait(false))
            {
                var data = partitionEvent.Data;

                if (data is null)
                {
                    continue;
                }

                var body = data.EventBody.ToMemory();
                var bodyOwner = MemoryPool<byte>.Shared.Rent(body.Length);
                body.Span.CopyTo(bodyOwner.Memory.Span);

                try
                {
                    await internalWriter.WriteAsync(
                        new PartitionEventItem(
                            hub,
                            partitionId,
                            data.SequenceNumber,
                            bodyOwner,
                            body.Length),
                        session.Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (session.Token.IsCancellationRequested)
                {
                    bodyOwner.Dispose();
                    break;
                }
                catch (ChannelClosedException)
                {
                    bodyOwner.Dispose();
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (session.Token.IsCancellationRequested)
        {
            // The session was cancelled; the pump stops as part of orderly shutdown.
        }
        catch (Exception ex) when (session.Token.IsCancellationRequested
            && ex is ObjectDisposedException or EventHubsException)
        {
            // Teardown may dispose the consumer client while a read is in flight; cancellation is already underway.
        }
        catch (Exception ex)
        {
            outputWriter.TryComplete(ex);
        }
    }

    private void AddSubscription(EventHubsSubscription subscription)
    {
        lock (_subscriptions)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _subscriptions.Add(subscription);
        }
    }

    private void RemoveSubscription(EventHubsSubscription subscription)
    {
        lock (_subscriptions)
        {
            _subscriptions.Remove(subscription);
        }
    }

    private EventHubConsumerClient CreateConsumerClient(string hub)
    {
        var clientOptions = CreateClientOptions();

        if (!string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            var connectionString = options.ConnectionString;
            var properties = EventHubsConnectionStringProperties.Parse(connectionString);

            if (!string.IsNullOrEmpty(properties.EventHubName))
            {
                if (!properties.EventHubName.Equals(hub, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        "The entity-scoped Event Hubs connection string does not match the topic.");
                }

                return new EventHubConsumerClient(
                    options.ConsumerGroup,
                    connectionString,
                    clientOptions);
            }

            return new EventHubConsumerClient(
                options.ConsumerGroup,
                connectionString,
                hub,
                clientOptions);
        }

        return new EventHubConsumerClient(
            options.ConsumerGroup,
            options.FullyQualifiedNamespace,
            hub,
            options.Credential,
            clientOptions);
    }

    private EventHubConsumerClientOptions CreateClientOptions()
    {
        var clientOptions = new EventHubConsumerClientOptions();

        if (options.ConfigureClientOptions is { } configure)
        {
            clientOptions = configure(clientOptions);
        }

        return clientOptions;
    }

    private ReadEventOptions CreateReadOptions()
        => new()
        {
            MaximumWaitTime = options.MaximumWaitTime
        };

    internal static async Task<WriteOutcome> EmitAsync(
        ChannelWriter<EventMessage> writer,
        Dictionary<HubPartition, long> cursorMap,
        bool emitCursor,
        string hub,
        string partitionId,
        long sequenceNumber,
        ReadOnlyMemory<byte> body,
        CancellationToken cancellationToken)
    {
        var eventMessage = emitCursor
            ? CreateMessage(body.Span, hub, partitionId, sequenceNumber, cursorMap)
            : CreateMessage(body.Span);
        var outcome = await WriteMessageAsync(writer, eventMessage, cancellationToken)
            .ConfigureAwait(false);

        if (outcome is WriteOutcome.Delivered)
        {
            cursorMap[new HubPartition(hub, partitionId)] = sequenceNumber + 1;
        }

        return outcome;
    }

    internal static async Task<(
        Dictionary<HubPartition, long> CursorMap,
        Dictionary<HubPartition, EventPosition> StartPositions,
        Dictionary<string, HashSet<string>> PerHubKnownIds)> SeedFreshPartitionsAsync(
            IPartitionIdsSource idsSource,
            IPartitionPropertiesSource propertiesSource,
            bool startFromEarliest,
            TimeSpan seedingQueryTimeout,
            TimeSpan seedingDeadline,
            string[] topics,
            CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        var idsByHub = await GetPartitionIdsByHubAsync(
            idsSource,
            topics,
            seedingQueryTimeout,
            seedingDeadline,
            start,
            cancellationToken)
            .ConfigureAwait(false);
        var pending = new List<HubPartition>();
        var perHubKnownIds = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        for (var i = 0; i < topics.Length; i++)
        {
            var hub = topics[i];
            var ids = idsByHub[hub];
            var knownIds = new HashSet<string>(ids, StringComparer.Ordinal);
            perHubKnownIds[hub] = knownIds;

            for (var partitionIndex = 0; partitionIndex < ids.Length; partitionIndex++)
            {
                pending.Add(new HubPartition(hub, ids[partitionIndex]));
            }
        }

        var propertiesByPartition = await GetPartitionPropertiesByPartitionAsync(
            propertiesSource,
            pending,
            seedingQueryTimeout,
            seedingDeadline,
            start,
            cancellationToken)
            .ConfigureAwait(false);
        var cursorMap = new Dictionary<HubPartition, long>(pending.Count);
        var startPositions = new Dictionary<HubPartition, EventPosition>(pending.Count);

        for (var i = 0; i < pending.Count; i++)
        {
            var partition = pending[i];
            var properties = propertiesByPartition[partition];
            var baseline = startFromEarliest
                ? Math.Max(properties.BeginningSequenceNumber, 0)
                : properties.LastEnqueuedSequenceNumber + 1;
            cursorMap[partition] = baseline;
            startPositions[partition] = ResolveStartPosition(properties.IsEmpty, baseline);
        }

        return (cursorMap, startPositions, perHubKnownIds);
    }

    /// <summary>
    /// Resolves the reader start position for a partition from its emptiness and folded baseline.
    /// A non-empty partition starts at <paramref name="sequenceNumber"/> inclusive. An empty
    /// partition starts at <see cref="EventPosition.Earliest"/> because a sequence position with
    /// no backing event cannot be addressed, and for an empty partition Earliest resolves to the
    /// same folded baseline by construction, so the reader start still equals the folded baseline.
    /// </summary>
    internal static EventPosition ResolveStartPosition(bool isEmpty, long sequenceNumber)
        => isEmpty
            ? EventPosition.Earliest
            : EventPosition.FromSequenceNumber(sequenceNumber, isInclusive: true);

    internal static async Task<(
        Dictionary<HubPartition, long> CursorMap,
        Dictionary<HubPartition, EventPosition> StartPositions,
        Dictionary<string, HashSet<string>> PerHubKnownIds)> ResolveResumeAsync(
        IPartitionIdsSource idsSource,
        IPartitionPropertiesSource propertiesSource,
        AzureEventHubsResumeState resumeState,
        TimeSpan seedingQueryTimeout,
        TimeSpan seedingDeadline,
        string[] topics,
        CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        var idsByHub = await GetPartitionIdsByHubAsync(
            idsSource,
            topics,
            seedingQueryTimeout,
            seedingDeadline,
            start,
            cancellationToken)
            .ConfigureAwait(false);
        var partitionsToLoad = new List<HubPartition>();
        var perHubKnownIds = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        for (var i = 0; i < topics.Length; i++)
        {
            var hub = topics[i];
            var liveIds = new HashSet<string>(idsByHub[hub], StringComparer.Ordinal);
            perHubKnownIds[hub] = liveIds;

            if (!resumeState.MintedPartitionIds.TryGetValue(hub, out var mintedIds))
            {
                throw new InvalidEventMessageCursorException();
            }

            foreach (var partitionId in mintedIds)
            {
                if (!liveIds.Contains(partitionId))
                {
                    throw new InvalidEventMessageCursorException();
                }

                partitionsToLoad.Add(new HubPartition(hub, partitionId));
            }

            foreach (var partitionId in liveIds)
            {
                if (!mintedIds.Contains(partitionId))
                {
                    partitionsToLoad.Add(new HubPartition(hub, partitionId));
                }
            }
        }

        var propertiesByPartition = await GetPartitionPropertiesByPartitionAsync(
            propertiesSource,
            partitionsToLoad,
            seedingQueryTimeout,
            seedingDeadline,
            start,
            cancellationToken)
            .ConfigureAwait(false);
        var cursorMap = new Dictionary<HubPartition, long>(partitionsToLoad.Count);
        var startPositions = new Dictionary<HubPartition, EventPosition>(partitionsToLoad.Count);

        for (var i = 0; i < topics.Length; i++)
        {
            var hub = topics[i];
            var liveIds = perHubKnownIds[hub];
            var mintedIds = resumeState.MintedPartitionIds[hub];

            foreach (var partitionId in mintedIds)
            {
                var partition = new HubPartition(hub, partitionId);

                if (!resumeState.NextSequenceNumbers.TryGetValue(partition, out var next))
                {
                    throw new InvalidEventMessageCursorException();
                }

                var properties = propertiesByPartition[partition];

                if (next < properties.BeginningSequenceNumber)
                {
                    throw new InvalidEventMessageCursorException();
                }

                if (next > properties.LastEnqueuedSequenceNumber + 1)
                {
                    properties = await GetPartitionPropertiesWithRetryAsync(
                        propertiesSource,
                        partition,
                        seedingQueryTimeout,
                        seedingDeadline,
                        start,
                        cancellationToken)
                        .ConfigureAwait(false);

                    if (next > properties.LastEnqueuedSequenceNumber + 1)
                    {
                        throw new InvalidEventMessageCursorException();
                    }
                }

                cursorMap[partition] = next;
                startPositions[partition] = ResolveStartPosition(properties.IsEmpty, next);
            }

            foreach (var partitionId in liveIds)
            {
                if (mintedIds.Contains(partitionId))
                {
                    continue;
                }

                var partition = new HubPartition(hub, partitionId);
                var properties = propertiesByPartition[partition];
                var baseline = Math.Max(properties.BeginningSequenceNumber, 0);
                cursorMap[partition] = baseline;
                startPositions[partition] = ResolveStartPosition(properties.IsEmpty, baseline);
            }
        }

        return (cursorMap, startPositions, perHubKnownIds);
    }

    private static async Task<Dictionary<string, string[]>> GetPartitionIdsByHubAsync(
        IPartitionIdsSource idsSource,
        string[] hubs,
        TimeSpan queryTimeout,
        TimeSpan deadline,
        long start,
        CancellationToken cancellationToken)
    {
        var results = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var remaining = new List<string>(hubs);

        while (remaining.Count > 0)
        {
            var budgetLeft = deadline - Stopwatch.GetElapsedTime(start);

            if (budgetLeft <= TimeSpan.Zero)
            {
                break;
            }

            var madeProgress = false;

            for (var i = remaining.Count - 1; i >= 0; i--)
            {
                budgetLeft = deadline - Stopwatch.GetElapsedTime(start);

                if (budgetLeft <= TimeSpan.Zero)
                {
                    break;
                }

                var hub = remaining[i];

                try
                {
                    results[hub] = await QueryPartitionIdsAsync(
                        idsSource,
                        hub,
                        queryTimeout,
                        budgetLeft,
                        cancellationToken)
                        .ConfigureAwait(false);
                    remaining.RemoveAt(i);
                    madeProgress = true;
                }
                catch (Exception ex) when (IsMetadataRetryException(ex, cancellationToken))
                {
                    // Transient metadata failure; the hub stays in the remaining list and is retried on the next sweep.
                }
            }

            if (!madeProgress && remaining.Count > 0)
            {
                budgetLeft = deadline - Stopwatch.GetElapsedTime(start);
                await DelayBeforeRetryAsync(budgetLeft, cancellationToken).ConfigureAwait(false);
            }
        }

        if (remaining.Count > 0)
        {
            var names = string.Join(", ", remaining.Select(static h => $"'{h}'"));
            throw new EventStreamSeedingException(
                "The Azure Event Hubs subscription could not establish partition IDs for the following "
                + $"hubs within the seeding deadline: {names}.");
        }

        return results;
    }

    private static async Task<Dictionary<HubPartition, PartitionProperties>>
        GetPartitionPropertiesByPartitionAsync(
            IPartitionPropertiesSource propertiesSource,
            List<HubPartition> partitions,
            TimeSpan queryTimeout,
            TimeSpan deadline,
            long start,
            CancellationToken cancellationToken)
    {
        var results = new Dictionary<HubPartition, PartitionProperties>(partitions.Count);
        var remaining = new List<HubPartition>(partitions);

        while (remaining.Count > 0)
        {
            var budgetLeft = deadline - Stopwatch.GetElapsedTime(start);

            if (budgetLeft <= TimeSpan.Zero)
            {
                break;
            }

            var madeProgress = false;

            for (var i = remaining.Count - 1; i >= 0; i--)
            {
                budgetLeft = deadline - Stopwatch.GetElapsedTime(start);

                if (budgetLeft <= TimeSpan.Zero)
                {
                    break;
                }

                var partition = remaining[i];

                try
                {
                    results[partition] = await QueryPartitionPropertiesAsync(
                        propertiesSource,
                        partition,
                        queryTimeout,
                        budgetLeft,
                        cancellationToken)
                        .ConfigureAwait(false);
                    remaining.RemoveAt(i);
                    madeProgress = true;
                }
                catch (Exception ex) when (IsMetadataRetryException(ex, cancellationToken))
                {
                    // Transient metadata failure; the partition stays in the remaining list and is retried on the next sweep.
                }
            }

            if (!madeProgress && remaining.Count > 0)
            {
                budgetLeft = deadline - Stopwatch.GetElapsedTime(start);
                await DelayBeforeRetryAsync(budgetLeft, cancellationToken).ConfigureAwait(false);
            }
        }

        if (remaining.Count > 0)
        {
            var names = string.Join(", ", remaining.Select(p => $"'{p.Hub}[{p.PartitionId}]'"));
            throw new EventStreamSeedingException(
                "The Azure Event Hubs subscription could not establish start positions for the following "
                + $"partitions within the seeding deadline: {names}.");
        }

        return results;
    }

    private static async Task<PartitionProperties> GetPartitionPropertiesWithRetryAsync(
        IPartitionPropertiesSource propertiesSource,
        HubPartition partition,
        TimeSpan queryTimeout,
        TimeSpan deadline,
        long start,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            var budgetLeft = deadline - Stopwatch.GetElapsedTime(start);

            if (budgetLeft <= TimeSpan.Zero)
            {
                break;
            }

            try
            {
                return await QueryPartitionPropertiesAsync(
                    propertiesSource,
                    partition,
                    queryTimeout,
                    budgetLeft,
                    cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (IsMetadataRetryException(ex, cancellationToken))
            {
                budgetLeft = deadline - Stopwatch.GetElapsedTime(start);
                await DelayBeforeRetryAsync(budgetLeft, cancellationToken).ConfigureAwait(false);
            }
        }

        throw new EventStreamSeedingException(
            "The Azure Event Hubs subscription could not establish start positions for the following "
            + "partitions within the seeding deadline: "
            + $"'{partition.Hub}[{partition.PartitionId}]'.");
    }

    private static async Task<string[]> QueryPartitionIdsAsync(
        IPartitionIdsSource idsSource,
        string hub,
        TimeSpan queryTimeout,
        TimeSpan budgetLeft,
        CancellationToken cancellationToken)
    {
        var perQuery = budgetLeft < queryTimeout ? budgetLeft : queryTimeout;
        using var queryCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        queryCts.CancelAfter(perQuery);
        return await idsSource.GetPartitionIdsAsync(hub, queryCts.Token).ConfigureAwait(false);
    }

    private static async Task<PartitionProperties> QueryPartitionPropertiesAsync(
        IPartitionPropertiesSource propertiesSource,
        HubPartition partition,
        TimeSpan queryTimeout,
        TimeSpan budgetLeft,
        CancellationToken cancellationToken)
    {
        var perQuery = budgetLeft < queryTimeout ? budgetLeft : queryTimeout;
        using var queryCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        queryCts.CancelAfter(perQuery);
        return await propertiesSource.GetPartitionPropertiesAsync(
            partition.Hub,
            partition.PartitionId,
            queryCts.Token)
            .ConfigureAwait(false);
    }

    private static async Task DelayBeforeRetryAsync(
        TimeSpan budgetLeft,
        CancellationToken cancellationToken)
    {
        if (budgetLeft <= TimeSpan.Zero)
        {
            return;
        }

        var delay = budgetLeft < s_metadataRetryDelay ? budgetLeft : s_metadataRetryDelay;
        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsMetadataRetryException(
        Exception exception,
        CancellationToken cancellationToken)
        => exception is EventHubsException
            or TimeoutException
            || exception is OperationCanceledException && !cancellationToken.IsCancellationRequested;

    private static bool IsDiscoveryTransientException(Exception exception)
        => exception is EventHubsException
            or TimeoutException
            or OperationCanceledException;

    private async Task PumpFanInAsync(
        EventHubConsumerClient client,
        ChannelWriter<EventMessage> writer,
        bool startReadingAtEarliestEvent,
        CancellationToken cancellationToken)
    {
        try
        {
            var receiverReady = false;

            await foreach (var partitionEvent in client
                .ReadEventsAsync(
                    startReadingAtEarliestEvent,
                    CreateReadOptions(),
                    cancellationToken)
                .ConfigureAwait(false))
            {
                if (!receiverReady)
                {
                    receiverReady = true;
                    options.OnReceiverReady?.Invoke();
                }

                if (partitionEvent.Data is null)
                {
                    continue;
                }

                var eventMessage = CreateMessage(partitionEvent.Data.EventBody.ToMemory().Span);

                if (await WriteMessageAsync(writer, eventMessage, cancellationToken)
                    .ConfigureAwait(false) is WriteOutcome.Closed)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The subscription was cancelled; the pump stops as part of orderly shutdown.
        }
        catch (ChannelClosedException)
        {
            // The output channel was completed by another task which already reported the reason.
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested
            && ex is ObjectDisposedException or EventHubsException)
        {
            // Teardown may dispose the consumer client while a read is in flight; cancellation is already underway.
        }
        catch (Exception ex)
        {
            writer.TryComplete(ex);
        }
    }

    private static async ValueTask<WriteOutcome> WriteMessageAsync(
        ChannelWriter<EventMessage> writer,
        EventMessage eventMessage,
        CancellationToken cancellationToken)
    {
        try
        {
            if (writer.TryWrite(eventMessage))
            {
                return WriteOutcome.Delivered;
            }

            await writer.WriteAsync(eventMessage, cancellationToken).ConfigureAwait(false);
            return WriteOutcome.Delivered;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            eventMessage.Dispose();
            return WriteOutcome.Closed;
        }
        catch (ChannelClosedException)
        {
            eventMessage.Dispose();
            return WriteOutcome.Closed;
        }
    }

    private static async IAsyncEnumerable<EventMessage> ReadMessagesAsync(
        ChannelReader<EventMessage> reader,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (true)
        {
            EventMessage? message;

            try
            {
                if (!await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }

                if (!reader.TryRead(out message))
                {
                    continue;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                if (reader.Completion.IsCompleted)
                {
                    await reader.Completion.ConfigureAwait(false);
                }

                break;
            }

            yield return message;
        }
    }

    private static async ValueTask DisposeClientAsync(EventHubConsumerClient client)
    {
        try
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // The client was already disposed elsewhere; disposing twice is a no-op.
        }
    }

    private static EventMessage CreateMessage(ReadOnlySpan<byte> body)
    {
        var owner = MemoryPool<byte>.Shared.Rent(body.Length);
        body.CopyTo(owner.Memory.Span);

        return new EventMessage(owner, 0..body.Length, 0..0);
    }

    private static EventMessage CreateMessage(
        ReadOnlySpan<byte> body,
        string hub,
        string partitionId,
        long sequenceNumber,
        Dictionary<HubPartition, long> cursorMap)
    {
        var key = new HubPartition(hub, partitionId);
        var hadPrevious = cursorMap.TryGetValue(key, out var previous);
        var nextSequenceNumber = sequenceNumber + 1;
        cursorMap[key] = nextSequenceNumber;

        try
        {
            var rawCursorLength = AzureEventHubsCompositeCursorFormatter.GetFormattedLength(cursorMap);

            byte[]? rented = null;
            var rawCursor = rawCursorLength <= 256
                ? stackalloc byte[rawCursorLength]
                : rented = ArrayPool<byte>.Shared.Rent(rawCursorLength);

            try
            {
                AzureEventHubsCompositeCursorFormatter.Format(
                    cursorMap,
                    rawCursor[..rawCursorLength]);
                return EncodeMessage(body, rawCursor[..rawCursorLength]);
            }
            finally
            {
                if (rented is not null)
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
        }
        finally
        {
            if (hadPrevious)
            {
                cursorMap[key] = previous;
            }
            else
            {
                cursorMap.Remove(key);
            }
        }
    }

    private static EventMessage EncodeMessage(ReadOnlySpan<byte> body, ReadOnlySpan<byte> rawCursor)
    {
        var cursorLength = GetBase64EncodedLength(rawCursor.Length);
        var owner = MemoryPool<byte>.Shared.Rent(body.Length + cursorLength);
        body.CopyTo(owner.Memory.Span);

        if (Base64.EncodeToUtf8(
                rawCursor,
                owner.Memory.Span[body.Length..],
                out _,
                out var bytesWritten) is not OperationStatus.Done)
        {
            owner.Dispose();
            throw new InvalidOperationException("The Azure Event Hubs cursor could not be encoded.");
        }

        return new EventMessage(
            owner,
            0..body.Length,
            body.Length..(body.Length + bytesWritten));
    }

    private static int GetBase64EncodedLength(int length)
        => (length + 2) / 3 * 4;

    private static List<HubPartition> CreateSeededPartitionsList(
        Dictionary<HubPartition, EventPosition> startPositions)
    {
        var partitions = new List<HubPartition>(startPositions.Keys);
        partitions.Sort(static (left, right) =>
        {
            var hubComparison = StringComparer.Ordinal.Compare(left.Hub, right.Hub);

            if (hubComparison != 0)
            {
                return hubComparison;
            }

            return StringComparer.Ordinal.Compare(left.PartitionId, right.PartitionId);
        });
        return partitions;
    }

    private static void DisposeQueuedMessages(Channel<EventMessage> channel)
    {
        while (channel.Reader.TryRead(out var message))
        {
            message.Dispose();
        }
    }

    private static void DisposeQueuedAggregatorItems(Channel<AggregatorItem> channel)
    {
        while (channel.Reader.TryRead(out var item))
        {
            DisposeAggregatorItem(item);
        }
    }

    private static void DisposeAggregatorItem(AggregatorItem item)
    {
        if (item is PartitionEventItem eventItem)
        {
            eventItem.BodyOwner.Dispose();
        }
    }

    internal abstract class AggregatorItem;

    internal sealed class PartitionEventItem(
        string hub,
        string partitionId,
        long sequenceNumber,
        IMemoryOwner<byte> bodyOwner,
        int bodyLength) : AggregatorItem
    {
        public string Hub { get; } = hub;

        public string PartitionId { get; } = partitionId;

        public long SequenceNumber { get; } = sequenceNumber;

        public IMemoryOwner<byte> BodyOwner { get; } = bodyOwner;

        public int BodyLength { get; } = bodyLength;
    }

    internal sealed class PartitionDiscoveredItem(
        string hub,
        string partitionId,
        long baseline,
        bool isEmpty) : AggregatorItem
    {
        public string Hub { get; } = hub;

        public string PartitionId { get; } = partitionId;

        public long Baseline { get; } = baseline;

        public bool IsEmpty { get; } = isEmpty;
    }

    private abstract class EventHubsSubscription(
        AzureEventHubsEventStreamBroker broker,
        SubscriptionSession session) : IEventStreamSubscription
    {
#if NET9_0_OR_GREATER
        private readonly Lock _sync = new();
#else
        private readonly object _sync = new();
#endif
        private readonly List<EventHubConsumerClient> _clients = [];
        private volatile bool _disposed;

        protected AzureEventHubsEventStreamBroker Broker => broker;

        protected SubscriptionSession Session => session;

        protected CancellationToken Token => session.Token;

        public async Task StartAsync()
        {
            Token.ThrowIfCancellationRequested();
            await EstablishAsync().ConfigureAwait(false);
        }

        public abstract IAsyncEnumerable<EventMessage> ReadEventsAsync(
            CancellationToken cancellationToken);

        public void Cancel()
            => session.Cancel();

        public async ValueTask DisposeAsync()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
            }

            try
            {
                session.Cancel();
                await session.WaitForAllAsync().ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    await DisposeClientsAsync().ConfigureAwait(false);
                }
                finally
                {
                    ReleaseChannels();
                    broker.RemoveSubscription(this);
                    session.Dispose();
                }
            }
        }

        protected abstract Task EstablishAsync();

        protected abstract void ReleaseChannels();

        protected async ValueTask<EventHubConsumerClient> CreateClientAsync(string hub)
        {
            var client = broker.CreateConsumerClient(hub);

            lock (_sync)
            {
                if (!_disposed)
                {
                    _clients.Add(client);
                    return client;
                }
            }

            await DisposeClientAsync(client).ConfigureAwait(false);
            throw new ObjectDisposedException(GetType().Name);
        }

        protected void ThrowIfDisposed()
            => ObjectDisposedException.ThrowIf(_disposed, this);

        protected void StartReaders(Action startReaders)
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                startReaders();
            }
        }

        private async ValueTask DisposeClientsAsync()
        {
            EventHubConsumerClient[] clients;

            lock (_sync)
            {
                clients = [.. _clients];
                _clients.Clear();
            }

            ExceptionDispatchInfo? failure = null;

            for (var i = 0; i < clients.Length; i++)
            {
                try
                {
                    await DisposeClientAsync(clients[i]).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    failure ??= ExceptionDispatchInfo.Capture(ex);
                }
            }

            failure?.Throw();
        }
    }

    private sealed class PassthroughSubscription(
        AzureEventHubsEventStreamBroker broker,
        AzureEventHubsEventStreamOptions options,
        SubscriptionSession session,
        string[] hubs) : EventHubsSubscription(broker, session)
    {
        private readonly EventHubConsumerClient?[] _hubClients =
            new EventHubConsumerClient?[hubs.Length];

        private Channel<EventMessage>? _channel;

        public override async IAsyncEnumerable<EventMessage> ReadEventsAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            ThrowIfDisposed();

            var subscriptionToken = Token;

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                subscriptionToken);

            if (_channel is null)
            {
                var receiverReady = false;
                var enumerator = _hubClients[0]!
                    .ReadEventsAsync(
                        options.StartFromEarliest,
                        Broker.CreateReadOptions(),
                        linked.Token)
                    .GetAsyncEnumerator(linked.Token);

                try
                {
                    while (true)
                    {
                        bool hasEvent;

                        try
                        {
                            hasEvent = await enumerator.MoveNextAsync().ConfigureAwait(false);
                        }
                        catch (Exception ex) when (subscriptionToken.IsCancellationRequested
                            && ex is OperationCanceledException
                                or ObjectDisposedException
                                or EventHubsException)
                        {
                            // Disposal cancelled the read or closed the client under it, and the
                            // stream ends like a cancelled read.
                            break;
                        }

                        if (!hasEvent)
                        {
                            break;
                        }

                        if (!receiverReady)
                        {
                            receiverReady = true;
                            options.OnReceiverReady?.Invoke();
                        }

                        if (enumerator.Current.Data is null)
                        {
                            continue;
                        }

                        yield return CreateMessage(
                            enumerator.Current.Data.EventBody.ToMemory().Span);
                    }
                }
                finally
                {
                    try
                    {
                        await enumerator.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex) when (subscriptionToken.IsCancellationRequested
                        && ex is OperationCanceledException
                            or ObjectDisposedException
                            or EventHubsException)
                    {
                        // The client was closed by the disposal that cancelled the subscription.
                    }
                }
            }
            else
            {
                StartReaders(StartPumps);

                await foreach (var message in ReadMessagesAsync(_channel.Reader, linked.Token)
                    .ConfigureAwait(false))
                {
                    yield return message;
                }
            }
        }

        protected override async Task EstablishAsync()
        {
            if (hubs.Length > 1)
            {
                _channel = options.CreateMessageChannel();
            }

            for (var i = 0; i < hubs.Length; i++)
            {
                var client = await CreateClientAsync(hubs[i]).ConfigureAwait(false);
                _hubClients[i] = client;

                try
                {
                    // An unreachable or missing hub fails here instead of on the first read.
                    await QueryPartitionIdsAsync(
                        new EventHubsPartitionSource(
                            new Dictionary<string, EventHubConsumerClient> { [hubs[i]] = client }),
                        hubs[i],
                        options.SeedingQueryTimeout,
                        budgetLeft: TimeSpan.MaxValue,
                        Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!Token.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        "The Azure Event Hubs subscription could not list the partitions of hub "
                        + $"'{hubs[i]}' within the seeding query timeout.");
                }
            }
        }

        protected override void ReleaseChannels()
        {
            if (_channel is not null)
            {
                _channel.Writer.TryComplete();
                DisposeQueuedMessages(_channel);
            }
        }

        private void StartPumps()
        {
            for (var i = 0; i < _hubClients.Length; i++)
            {
                var pumpTask = Broker.PumpFanInAsync(
                    _hubClients[i]!,
                    _channel!.Writer,
                    options.StartFromEarliest,
                    Token);
                Session.RegisterPumpTask(pumpTask);
            }
        }
    }

    private sealed class TrackedSubscription(
        AzureEventHubsEventStreamBroker broker,
        AzureEventHubsEventStreamOptions options,
        SubscriptionSession session,
        string[] hubs,
        AzureEventHubsResumeState? resumeState,
        bool emitCursor) : EventHubsSubscription(broker, session)
    {
        private readonly Dictionary<string, EventHubConsumerClient> _hubClients =
            [with(StringComparer.Ordinal)];

        private Channel<EventMessage>? _outputChannel;
        private Channel<AggregatorItem>? _internalChannel;
        private EventHubsPartitionSource? _partitionSource;
        private SeededState? _seeded;

        public override async IAsyncEnumerable<EventMessage> ReadEventsAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            ThrowIfDisposed();

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                Token);

            StartReaders(StartReaderTasks);

            await foreach (var message in ReadMessagesAsync(_outputChannel!.Reader, linked.Token)
                .ConfigureAwait(false))
            {
                yield return message;
            }
        }

        protected override async Task EstablishAsync()
        {
            _outputChannel = options.CreateMessageChannel();
            _internalChannel = Channel.CreateBounded<AggregatorItem>(
                new BoundedChannelOptions(8)
                {
                    SingleReader = true,
                    SingleWriter = false,
                    FullMode = BoundedChannelFullMode.Wait
                });

            for (var i = 0; i < hubs.Length; i++)
            {
                _hubClients.Add(hubs[i], await CreateClientAsync(hubs[i]).ConfigureAwait(false));
            }

            _partitionSource = new EventHubsPartitionSource(_hubClients);

            var (cursorMap, startPositions, perHubKnownIds) = resumeState is null
                ? await SeedFreshPartitionsAsync(
                    _partitionSource,
                    _partitionSource,
                    options.StartFromEarliest,
                    options.SeedingQueryTimeout,
                    options.SeedingDeadline,
                    hubs,
                    Token)
                    .ConfigureAwait(false)
                : await ResolveResumeAsync(
                    _partitionSource,
                    _partitionSource,
                    resumeState,
                    options.SeedingQueryTimeout,
                    options.SeedingDeadline,
                    hubs,
                    Token)
                    .ConfigureAwait(false);

            options.OnPartitionsSeeded?.Invoke(CreateSeededPartitionsList(startPositions));
            _seeded = new SeededState(cursorMap, startPositions, perHubKnownIds);
        }

        protected override void ReleaseChannels()
        {
            if (_outputChannel is not null)
            {
                _outputChannel.Writer.TryComplete();
                DisposeQueuedMessages(_outputChannel);
            }

            if (_internalChannel is not null)
            {
                _internalChannel.Writer.TryComplete();
                DisposeQueuedAggregatorItems(_internalChannel);
            }
        }

        private void StartReaderTasks()
        {
            var seeded = _seeded!;
            var outputWriter = _outputChannel!.Writer;
            var internalReader = _internalChannel!.Reader;
            var internalWriter = _internalChannel.Writer;

            var aggregatorTask = Broker.RunAggregatorAsync(
                seeded.CursorMap,
                emitCursor,
                _hubClients,
                outputWriter,
                internalReader,
                internalWriter,
                Session);
            Session.SetAggregatorTask(aggregatorTask);

            // One reader per (hub, partition) pair;
            // see AzureEventHubsEventStreamOptions.ConsumerGroup
            // for the per-group reader budget.
            foreach (var (partition, startPosition) in seeded.StartPositions)
            {
                var pumpTask = Broker.StartPartitionPump(
                    partition.Hub,
                    partition.PartitionId,
                    startPosition,
                    _hubClients,
                    internalWriter,
                    outputWriter,
                    Session);
                Session.RegisterPumpTask(pumpTask);
            }

            var discoveryTask = Broker.RunDiscoveryAsync(
                hubs,
                _partitionSource!,
                _partitionSource!,
                seeded.PerHubKnownIds,
                internalWriter,
                outputWriter,
                Session);
            Session.SetDiscoveryTask(discoveryTask);
        }

        private sealed record SeededState(
            Dictionary<HubPartition, long> CursorMap,
            Dictionary<HubPartition, EventPosition> StartPositions,
            Dictionary<string, HashSet<string>> PerHubKnownIds);
    }

    private sealed class SubscriptionSession : IDisposable
    {
        private readonly object _sync = new();
        private readonly CancellationTokenSource _cts;
        private readonly List<Task> _pumpTasks = [];
        private Task? _aggregatorTask;
        private Task? _discoveryTask;

        public SubscriptionSession(CancellationToken cancellationToken)
        {
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }

        public CancellationToken Token => _cts.Token;

        public void SetAggregatorTask(Task aggregatorTask)
        {
            lock (_sync)
            {
                _aggregatorTask = aggregatorTask;
            }
        }

        public void SetDiscoveryTask(Task discoveryTask)
        {
            lock (_sync)
            {
                _discoveryTask = discoveryTask;
            }
        }

        public void RegisterPumpTask(Task pumpTask)
        {
            lock (_sync)
            {
                _pumpTasks.Add(pumpTask);
            }
        }

        public void Cancel()
        {
            if (!_cts.IsCancellationRequested)
            {
                _cts.Cancel();
            }
        }

        public async Task WaitForAllAsync()
        {
            await WaitForAggregatorAsync().ConfigureAwait(false);
            await WaitForDiscoveryAsync().ConfigureAwait(false);
            await WaitForPumpsAsync().ConfigureAwait(false);
        }

        public Task WaitForAggregatorAsync()
            => WaitForSessionTaskAsync(GetAggregatorTask());

        public Task WaitForDiscoveryAsync()
            => WaitForSessionTaskAsync(GetDiscoveryTask());

        public async Task WaitForPumpsAsync()
        {
            Task[] pumpTasks;

            lock (_sync)
            {
                pumpTasks = [.. _pumpTasks];
            }

            for (var i = 0; i < pumpTasks.Length; i++)
            {
                await WaitForSessionTaskAsync(pumpTasks[i]).ConfigureAwait(false);
            }
        }

        private Task? GetAggregatorTask()
        {
            lock (_sync)
            {
                return _aggregatorTask;
            }
        }

        private Task? GetDiscoveryTask()
        {
            lock (_sync)
            {
                return _discoveryTask;
            }
        }

        private static async Task WaitForSessionTaskAsync(Task? task)
        {
            if (task is null)
            {
                return;
            }

            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The task was cancelled as part of session shutdown; that is the expected outcome here.
            }
            catch (Exception ex) when (ex is ObjectDisposedException or EventHubsException)
            {
                // The task observed the client teardown; the fault was already surfaced via the output channel.
            }
        }

        public void Dispose()
        {
            _cts.Dispose();
        }
    }

    internal enum WriteOutcome
    {
        Delivered,
        Closed
    }
}
