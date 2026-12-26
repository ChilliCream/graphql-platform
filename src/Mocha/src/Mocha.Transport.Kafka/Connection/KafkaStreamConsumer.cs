using Confluent.Kafka;
using Microsoft.Extensions.Logging;

namespace Mocha.Transport.Kafka;

/// <summary>
/// Reads one topic for one group on a thread of its own, and creates the consumer again when a fatal
/// error stops it.
/// </summary>
internal sealed class KafkaStreamConsumer : IStreamSource
{
    private static readonly TimeSpan s_requestTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan s_pollTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan s_pendingPollTimeout = TimeSpan.FromMilliseconds(5);
    private static readonly TimeSpan s_firstPause = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan s_longestPause = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan s_provingTime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan s_leaveTimeout = TimeSpan.FromSeconds(5);

    // Stand for the objects of a buffered record and of each of its headers.
    private const int RecordOverhead = 512;
    private const int HeaderOverhead = 128;

    private readonly string _topic;
    private readonly ConsumerConfig _config;
    private readonly ILogger _logger;
    private readonly TimeProvider _timeProvider;

    // Ends the reading. Draining follows.
    private readonly CancellationTokenSource _stopping = new();

    // Ends the draining.
    private readonly CancellationTokenSource _aborting = new();
    private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private StreamProcessor<ConsumeResult<byte[]?, byte[]>> _processor = null!;
    private volatile KafkaStreamClient? _client;

    // The fatal error of the current client. The other one is why the client before ended, or could not be
    // created, until a client is proven.
    private volatile Error? _fatalError;
    private volatile Error? _replacedError;

    // The last error that names no partition, until partitions are assigned.
    private volatile Error? _groupError;

    // The number of partitions of the topic when the process first read it.
    private int _partitionCount;

    public KafkaStreamConsumer(string topic, ConsumerConfig config, ILogger logger, TimeProvider timeProvider)
    {
        _topic = topic;
        _config = config;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Why the consumer does not work, or <c>null</c> when it does. The error of the client before counts
    /// until the new one has read a record or has run for 30 seconds, and an error of the group counts
    /// while no partition is owned.
    /// </summary>
    public Error? UnhealthyError
        => _fatalError ?? _replacedError ?? (_processor.HasAssignments ? null : _groupError);

    /// <summary>
    /// The processor of the records, once the consumer is started.
    /// </summary>
    internal StreamProcessor<ConsumeResult<byte[]?, byte[]>> Processor => _processor;

    /// <summary>
    /// The client that reads at the moment.
    /// </summary>
    internal IConsumer<byte[]?, byte[]>? Client => _client?.Consumer;

    /// <summary>
    /// Starts to read on a new thread.
    /// </summary>
    public void Start(StreamProcessor<ConsumeResult<byte[]?, byte[]>> processor)
    {
        _processor = processor;

        new Thread(Run) { IsBackground = true, Name = "Mocha Kafka consumer of " + _topic }.UnsafeStart();
    }

    /// <summary>
    /// Stops reading, waits for the running handlers until the token is cancelled, commits and leaves
    /// the group. A broker that does not answer holds this up for 30 seconds at most.
    /// </summary>
    public async ValueTask StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync().ConfigureAwait(false);

        await using var abort = cancellationToken
            .UnsafeRegister(static state => _ = ((CancellationTokenSource)state!).CancelAsync(), _aborting)
            .ConfigureAwait(false);

        await _exited.Task
            .WaitAsync(_processor.StopTimeout, _timeProvider, cancellationToken)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        // A broker that does not answer must not hold up the stop. The thread ends by itself.
        await _exited.Task
            .WaitAsync(s_leaveTimeout, _timeProvider)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    public void Pause(int partition) => TryApply(partition, static (consumer, tp) => consumer.Pause([tp]));

    public void Resume(int partition) => TryApply(partition, static (consumer, tp) => consumer.Resume([tp]));

    public bool TryStart(int partition, long offset)
    {
        var client = _client!;
        var topicPartition = new TopicPartition(_topic, partition);

        // Assigned again with the offset, because the client cannot move a partition that failed to read.
        // It takes this as the answer to a revoke that it has not delivered yet, so a record can run twice.
        try
        {
            client.Consumer.IncrementalUnassign([topicPartition]);
        }
        catch (KafkaException ex)
        {
            // An earlier attempt has unassigned it already.
            _logger.PartitionNotAssigned(ex, _topic, partition);
        }

        try
        {
            client.Consumer.IncrementalAssign([new TopicPartitionOffset(topicPartition, offset)]);
            return true;
        }
        catch (KafkaException ex)
        {
            _logger.ClientCallFailed(ex, _topic, partition);
            return false;
        }
    }

    public bool TrySeek(int partition, long offset)
    {
        try
        {
            _client!.Consumer.Seek(new TopicPartitionOffset(_topic, partition, offset));
            return true;
        }
        catch (KafkaException ex)
        {
            _logger.ClientCallFailed(ex, _topic, partition);
            return false;
        }
    }

    public async Task<long?> GetCommittedAsync(int partition, CancellationToken cancellationToken)
    {
        var committed = await _client!
            .RunAsync(
                consumer => consumer.Committed([new TopicPartition(_topic, partition)], s_requestTimeout),
                cancellationToken)
            .ConfigureAwait(false);
        var offset = committed[0].Offset;

        return offset == Offset.Unset ? null : offset.Value;
    }

    public Task<long> ResolveStartAsync(
        int partition,
        StreamPosition position,
        CancellationToken cancellationToken)
        => _client!.RunAsync(
            consumer =>
            {
                var topicPartition = new TopicPartition(_topic, partition);

                // Read before the time is looked up, or a record that is written in between is skipped.
                var watermarks = consumer.QueryWatermarkOffsets(topicPartition, s_requestTimeout);

                if (position.Kind == StreamPositionKind.Time)
                {
                    var timestamp = new TopicPartitionTimestamp(topicPartition, new Timestamp(position.Time));
                    var offset = consumer.OffsetsForTimes([timestamp], s_requestTimeout)[0].Offset;

                    return offset == Offset.End ? watermarks.High.Value : offset.Value;
                }

                return position.Kind == StreamPositionKind.Earliest
                    ? watermarks.Low.Value
                    : watermarks.High.Value;
            },
            cancellationToken);

    public Task<(long First, long End)> GetRangeAsync(int partition, CancellationToken cancellationToken)
        => _client!.RunAsync(
            consumer =>
            {
                var watermarks = consumer.QueryWatermarkOffsets(
                    new TopicPartition(_topic, partition),
                    s_requestTimeout);

                return (watermarks.Low.Value, watermarks.High.Value);
            },
            cancellationToken);

    public Task<long> GetEndAsync(int partition, CancellationToken cancellationToken)
        => _client!.GetEndAsync(
            new TopicPartition(_topic, partition),
            _config.IsolationLevel ?? IsolationLevel.ReadCommitted,
            s_requestTimeout,
            cancellationToken);

    public Task CommitAsync(IReadOnlyList<StreamCommit> commits, CancellationToken cancellationToken)
    {
        var offsets = new TopicPartitionOffset[commits.Count];

        for (var i = 0; i < commits.Count; i++)
        {
            offsets[i] = new TopicPartitionOffset(_topic, commits[i].Partition, commits[i].Offset);
        }

        return _client!.RunAsync(
            consumer =>
            {
                consumer.Commit(offsets);
                return true;
            },
            cancellationToken);
    }

    private void TryApply(int partition, Action<IConsumer<byte[]?, byte[]>, TopicPartition> call)
    {
        try
        {
            call(_client!.Consumer, new TopicPartition(_topic, partition));
        }
        catch (KafkaException ex)
        {
            // The partition was revoked, and the client has not reported it yet.
            _logger.ClientCallFailed(ex, _topic, partition);
        }
    }

    private void Run()
    {
        var pause = s_firstPause;

        try
        {
            while (!_stopping.IsCancellationRequested)
            {
                var startedAt = _timeProvider.GetTimestamp();

                try
                {
                    var client = CreateClient();
                    _client = client;

                    try
                    {
                        if (Read(client) || _timeProvider.GetElapsedTime(startedAt) >= s_provingTime)
                        {
                            pause = s_firstPause;
                        }
                    }
                    finally
                    {
                        _replacedError = _fatalError ?? _replacedError;

                        // After a fatal error the client cannot commit, so its partitions are lost. Closing
                        // can block, and can still report partitions.
                        _processor.LoseAll();
                        client.Close();
                        _processor.LoseAll();
                    }
                }
                catch (Exception ex)
                {
                    _replacedError = ex is KafkaException kafka
                        ? kafka.Error
                        : new Error(ErrorCode.Local_Fail, ex.Message);
                    _logger.ConsumerFailed(ex, _topic, _config.GroupId);
                }

                if (!_stopping.IsCancellationRequested)
                {
                    _logger.ConsumerCreationScheduled(_topic, _config.GroupId, pause);

                    Task.Delay(pause, _timeProvider, _stopping.Token)
                        .ContinueWith(static _ => { }, TaskScheduler.Default)
                        .Wait();
                    pause = TimeSpan.FromTicks(Math.Min(pause.Ticks * 2, s_longestPause.Ticks));
                }
            }
        }
        finally
        {
            _processor.Complete();
            _exited.TrySetResult();
        }
    }

    // Returns whether a record was read, once the consumer stops or fails.
    private bool Read(KafkaStreamClient client)
    {
        var hasRead = false;
        var startedAt = _timeProvider.GetTimestamp();

        while (!_stopping.IsCancellationRequested)
        {
            if (!Poll(client, _processor.HasPending ? s_pendingPollTimeout : s_pollTimeout, ref hasRead))
            {
                return hasRead;
            }

            if (_replacedError is not null && _timeProvider.GetElapsedTime(startedAt) >= s_provingTime)
            {
                _replacedError = null;
            }
        }

        // The partitions stay assigned while their running records finish, so the group is kept alive.
        _processor.Stop();

        while (_processor.IsDraining
            && !_aborting.IsCancellationRequested
            && Poll(client, s_pendingPollTimeout, ref hasRead))
        {
        }

        // Commits while the client can still be used.
        _processor.Complete();

        return hasRead;
    }

    // Returns false when a fatal error stopped the consumer.
    private bool Poll(KafkaStreamClient client, TimeSpan timeout, ref bool hasRead)
    {
        try
        {
            var record = client.Consumer.Consume(timeout);

            if (record is { IsPartitionEOF: true })
            {
                _processor.ReportEnd(record.Partition.Value, record.Offset.Value);
            }
            else if (record is not null)
            {
                hasRead = true;
                _replacedError = null;
                var timestamp = record.Message.Timestamp;
                _processor.Receive(
                    record.Partition.Value,
                    record.Offset.Value,
                    record,
                    GetSize(record.Message),
                    timestamp.Type == TimestampType.NotAvailable ? null : timestamp.UnixTimestampMs);
            }
        }
        catch (ConsumeException ex) when (ex.Error.Code == ErrorCode.Local_AutoOffsetReset)
        {
            // The offset is not used, because the client can make it up from damaged data.
            _processor.ReportNoPosition(ex.ConsumerRecord.Partition.Value);
        }
        catch (ConsumeException ex) when (!ex.Error.IsFatal)
        {
            // Without an offset the error is of the group or the topic, and names no partition.
            if (ex.ConsumerRecord.Offset.Value < 0)
            {
                _logger.ClientError(ex.Error);
                _groupError = ex.Error;
                _processor.ReportErrorWithoutOffset();
            }
            else
            {
                _processor.ReportUnreadable(ex.ConsumerRecord.Partition.Value, ex);
            }
        }
        catch (KafkaException ex)
        {
            _logger.ClientError(ex.Error);

            if (ex.Error.IsFatal)
            {
                _fatalError = ex.Error;
            }
        }

        _processor.Tick();

        return _fatalError is null;
    }

    private static int GetSize(Message<byte[]?, byte[]> message)
    {
        var size = RecordOverhead + (message.Key?.Length ?? 0) + (message.Value?.Length ?? 0);

        if (message.Headers is { } headers)
        {
            for (var i = 0; i < headers.Count; i++)
            {
                var valueLength = headers[i].GetValueBytes()?.Length ?? 0;
                size += HeaderOverhead + headers[i].Key.Length + valueLength;
            }
        }

        return size;
    }

    private KafkaStreamClient CreateClient()
    {
        _fatalError = null;

        var consumer = new ConsumerBuilder<byte[]?, byte[]>(_config)
            .SetLogHandler((_, message) => _logger.ClientLog(message))
            .SetErrorHandler(
                (_, error) =>
                {
                    _logger.ClientError(error);

                    if (error.IsFatal)
                    {
                        _fatalError = error;
                    }
                })
            .SetPartitionsAssignedHandler(
                (_, partitions) =>
                {
                    _groupError = null;

                    foreach (var partition in partitions)
                    {
                        _processor.Assign(partition.Partition.Value, partition.Partition.Value >= _partitionCount);
                    }

                    return partitions.Select(static p => new TopicPartitionOffset(p, Offset.Unset));
                })
            .SetPartitionsRevokedHandler(
                (_, partitions) => _processor.Revoke(ToPartitionIds(partitions), _aborting.Token))
            .SetPartitionsLostHandler(
                (_, partitions) =>
                {
                    // The group has removed this member, which the client can report without an error.
                    _groupError ??= new Error(ErrorCode.Local_AssignmentLost);
                    _processor.Lose(ToPartitionIds(partitions));
                })
            .Build();

        try
        {
            if (_partitionCount == 0)
            {
                _partitionCount = GetPartitionCount(consumer);
            }

            consumer.Subscribe(_topic);

            return new KafkaStreamClient(consumer);
        }
        catch
        {
            consumer.Dispose();
            throw;
        }
    }

    private int GetPartitionCount(IConsumer<byte[]?, byte[]> consumer)
    {
        using var admin = new DependentAdminClientBuilder(consumer.Handle).Build();
        var topic = admin.GetMetadata(_topic, s_requestTimeout).Topics[0];

        if (topic.Error.IsError)
        {
            throw new KafkaException(topic.Error);
        }

        return topic.Partitions.Count;
    }

    private static int[] ToPartitionIds(List<TopicPartitionOffset> partitions)
    {
        var ids = new int[partitions.Count];

        for (var i = 0; i < ids.Length; i++)
        {
            ids[i] = partitions[i].Partition.Value;
        }

        return ids;
    }
}

internal static partial class KafkaStreamConsumerLogs
{
    [LoggerMessage(LogLevel.Error, "The Kafka consumer of '{Topic}' for the group '{Group}' failed.")]
    public static partial void ConsumerFailed(
        this ILogger logger,
        Exception exception,
        string topic,
        string group);

    [LoggerMessage(
        LogLevel.Warning,
        "The Kafka consumer of '{Topic}' for the group '{Group}' is created again in {Pause}.")]
    public static partial void ConsumerCreationScheduled(
        this ILogger logger,
        string topic,
        string group,
        TimeSpan pause);

    [LoggerMessage(LogLevel.Debug, "'{Topic}' partition {Partition} was not assigned.")]
    public static partial void PartitionNotAssigned(
        this ILogger logger,
        Exception exception,
        string topic,
        int partition);

    [LoggerMessage(LogLevel.Warning, "A call for '{Topic}' partition {Partition} failed.")]
    public static partial void ClientCallFailed(
        this ILogger logger,
        Exception exception,
        string topic,
        int partition);
}
