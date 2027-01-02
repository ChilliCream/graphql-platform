using Mocha.Transport.Kafka.Tests.Helpers;

namespace Mocha.Transport.Kafka.Tests;

/// <summary>
/// What a group has stored, after commits, handovers, shutdowns and crashes. Every test uses a group
/// with the name of its topic.
/// </summary>
public sealed class KafkaStreamPositionTests(KafkaFixture kafka)
{
    // Longer than the 5 seconds between two commits.
    private static readonly TimeSpan s_commitInterval = TimeSpan.FromSeconds(6);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Commit_Should_StopAtTheUnfinishedRecords_When_TheyRunOrAreBlocked()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await kafka.CreateTopicAsync(topic, partitions: 2);
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorder = new StreamRecorder
        {
            Handle = async delivery =>
            {
                if (delivery.Name == "blocked")
                {
                    throw new InvalidOperationException();
                }

                if (delivery.Name == "running")
                {
                    await running.Task;
                }
            }
        };
        await using var bus = await StreamBus.StartAsync(kafka.BootstrapServers, topic, topic, recorder);

        // act
        await kafka.ProduceAsync(bus, topic, 0, "done", "blocked", "after");
        await kafka.ProduceAsync(bus, topic, 1, "done", "running", "after");
        await StreamBus.WaitUntilAsync(
            () => kafka.GetCommitted(topic, topic, 0) == 1 && kafka.GetCommitted(topic, topic, 1) == 1);
        await Task.Delay(s_commitInterval, TestToken);

        // assert
        Assert.Equal(1, kafka.GetCommitted(topic, topic, 0));
        Assert.Equal(1, kafka.GetCommitted(topic, topic, 1));
        Assert.Equal(
            ["blocked", "done", "running"],
            recorder.All.Select(d => d.Name).Distinct().Order(StringComparer.Ordinal));
        running.SetResult();
    }

    [Fact]
    public async Task StopAsync_Should_CommitOnlyFinishedRecords_When_TheTokenIsCancelled()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var recorder = new StreamRecorder
        {
            Handle = async delivery =>
            {
                if (delivery.Name == "cancelled")
                {
                    // A handler that honors its token and returns without doing its work.
                    await Task
                        .Delay(Timeout.Infinite, delivery.CancellationToken)
                        .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }
            }
        };
        await using var first = await StreamBus.StartAsync(kafka.BootstrapServers, topic, topic, recorder);
        await kafka.ProduceAsync(first, topic, 0, "done", "cancelled", "after");
        await recorder.NextAsync(2);

        // act
        await AbortAsync(first);
        var committed = kafka.GetCommitted(topic, topic);
        var again = new StreamRecorder();
        await using var second = await StreamBus.StartAsync(kafka.BootstrapServers, topic, topic, again);
        var redelivered = await again.NextAsync(2);

        // assert
        Assert.Equal(1, committed);
        Assert.Equal(["cancelled", "after"], redelivered.Select(d => d.Name));
    }

    [Fact]
    public async Task Consume_Should_SkipNothing_When_TheProcessCrashesBeforeTheFirstCommitWithLatest()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await kafka.CreateTopicAsync(topic);
        var recorder = new StreamRecorder
        {
            Handle = static async delivery => await Task.Delay(Timeout.Infinite, delivery.CancellationToken)
        };
        await using var first = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            stream => stream.StartFrom(StreamPosition.Latest));
        await first.WaitForPartitionAsync();
        await kafka.ProduceAsync(first, topic, 0, "unfinished");
        await recorder.NextAsync();

        // act
        await AbortAsync(first);
        var again = new StreamRecorder();
        await using var second = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            again,
            stream => stream.StartFrom(StreamPosition.Latest));
        await second.WaitForPartitionAsync();
        await kafka.ProduceAsync(second, topic, 0, "next");
        var delivery = await again.NextAsync();

        // assert
        Assert.Equal("unfinished", delivery.Name);
    }

    [Fact]
    public async Task Rebalance_Should_HandTheNextRecordOn_When_AHandlerRuns()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await kafka.CreateTopicAsync(topic, partitions: 2);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new StreamRecorder
        {
            Handle = async delivery =>
            {
                if (delivery.Offset == 0)
                {
                    await release.Task.WaitAsync(delivery.CancellationToken);
                }
            }
        };
        await using var owner = await StreamBus.StartAsync(kafka.BootstrapServers, topic, topic, first);
        await kafka.ProduceAsync(owner, topic, 0, "a0", "a1", "a2");
        await kafka.ProduceAsync(owner, topic, 1, "b0", "b1", "b2");
        await first.NextAsync(2);
        var second = new StreamRecorder();

        // act
        await using var joiner = await StreamBus.StartAsync(kafka.BootstrapServers, topic, topic, second);

        // The owner gives up one partition and waits for its handler.
        await StreamBus.WaitUntilAsync(
            () => owner.Processor().GetAssignment(0) is null || owner.Processor().GetAssignment(1) is null);
        var movedEarly = second.HasMore;
        release.SetResult();
        var moved = await second.NextAsync(2);
        await StreamBus.WaitUntilAsync(() => first.All.Count + second.All.Count >= 6);

        // assert
        Assert.False(movedEarly);
        Assert.Equal([1L, 2L], moved.Select(d => d.Offset));
        Assert.Equal(
            ["a0", "a1", "a2", "b0", "b1", "b2"],
            first.All.Concat(second.All).Select(d => d.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Rebalance_Should_HandTheBlockedRecordOn_When_ItsPartitionMoves()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await kafka.CreateTopicAsync(topic, partitions: 2);
        var first = new StreamRecorder { Handle = static _ => throw new InvalidOperationException() };
        await using var owner = await StreamBus.StartAsync(kafka.BootstrapServers, topic, topic, first);
        await kafka.ProduceAsync(owner, topic, 0, "a0", "a1");
        await kafka.ProduceAsync(owner, topic, 1, "b0", "b1");
        await first.NextAsync(2);
        var second = new StreamRecorder();

        // act
        await using var joiner = await StreamBus.StartAsync(kafka.BootstrapServers, topic, topic, second);
        var moved = await second.NextAsync(2);
        await StreamBus.WaitUntilAsync(
            () => kafka.GetCommitted(topic, topic, moved[0].Partition) == 2);

        // assert
        Assert.Equal([0L, 1L], moved.Select(d => d.Offset));
        Assert.Equal(0, kafka.GetCommitted(topic, topic, 1 - moved[0].Partition));
    }

    [Fact]
    public async Task Consume_Should_ReadEveryPartition_When_TheClientCannotFetchTheStoredPosition()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await kafka.CreateTopicAsync(topic, partitions: 2);
        var recorder = new StreamRecorder();
        await using (var first = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder))
        {
            await kafka.ProduceAsync(first, topic, 0, "stored-0");
            await kafka.ProduceAsync(first, topic, 1, "stored-1");
            await recorder.NextAsync(2);
            await first.Runtime.StopAsync(TestToken);
        }

        await using var proxy = new OffsetFetchProxy(kafka.BootstrapServers, group: topic);
        proxy.FailsOffsetFetch = true;

        // The coordinator is back once the client has given up on its own request.
        var clientFailed = new ClientLogHook(
            "Failed to fetch committed offsets",
            () => proxy.FailsOffsetFetch = false);

        // act
        await using var bus = await StreamBus.StartAsync(
            proxy.BootstrapServers,
            topic,
            topic,
            recorder,
            configureBus: clientFailed.Register);
        await kafka.ProduceAsync(bus, topic, 1, "read-1");
        var delivery = await recorder.NextAsync();

        // assert
        Assert.False(proxy.FailsOffsetFetch);
        Assert.Equal((1, "read-1"), (delivery.Partition, delivery.Name));
    }

    [Fact]
    public async Task Consume_Should_ContinueAtTheFirstRecord_When_TheStoredPositionWasDeleted()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await kafka.CreateTopicAsync(topic);
        var recorder = new StreamRecorder();
        await using var publisher = await TestBus.StartAsync(
            kafka.BootstrapServers,
            configureBus: builder => builder.AddMessage<StreamEvent>(_ => { }));
        await kafka.ProduceAsync(publisher, topic, 0, "0", "1", "2", "3", "4");
        kafka.Commit(topic, topic, 0, 1);
        await kafka.DeleteRecordsBeforeAsync(topic, 0, 3);

        // act
        await using var bus = await StreamBus.StartAsync(kafka.BootstrapServers, topic, topic, recorder);
        var deliveries = await recorder.NextAsync(2);

        // assert
        Assert.Equal(["3", "4"], deliveries.Select(d => d.Name));
    }

    [Fact]
    public async Task Consume_Should_LeaveThePartition_When_TheStoredPositionIsBeyondTheEnd()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await kafka.CreateTopicAsync(topic, partitions: 2);
        var recorder = new StreamRecorder();
        kafka.Commit(topic, topic, 0, 100);

        // act
        await using var bus = await StreamBus.StartAsync(kafka.BootstrapServers, topic, topic, recorder);
        await kafka.ProduceAsync(bus, topic, 0, "stuck");
        await kafka.ProduceAsync(bus, topic, 1, "other");
        var delivery = await recorder.NextAsync();
        await StreamBus.WaitUntilAsync(() => bus.Processor().GetAssignment(0) is { IsStalled: true });
        await bus.Runtime.StopAsync(TestToken);

        // assert
        Assert.Equal("other", delivery.Name);
        Assert.Single(recorder.All);
        Assert.Equal(100, kafka.GetCommitted(topic, topic, 0));
    }

    private static async Task AbortAsync(TestBus bus)
    {
        try
        {
            await bus.Runtime.StopAsync(new CancellationToken(canceled: true));
        }
        catch (OperationCanceledException)
        {
            // The stop gave up on what was still running.
        }
    }
}
