using System.Diagnostics;
using Confluent.Kafka.Admin;
using Mocha.Transport.Kafka.Tests.Helpers;

namespace Mocha.Transport.Kafka.Tests;

/// <summary>
/// A broker that does not answer. The broker is one of its own, because the tests pause it.
/// </summary>
public sealed class KafkaStreamOutageTests(KafkaStreamOutageTests.Broker broker)
    : IClassFixture<KafkaStreamOutageTests.Broker>
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Commit_Should_BeStored_When_TheBrokerIsBackAfterAnOutage()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorder = new StreamRecorder { Handle = async _ => await release.Task };
        await using var bus = await StreamBus.StartAsync(
            broker.Kafka.BootstrapServers,
            topic,
            topic,
            recorder);
        await broker.Kafka.ProduceAsync(bus, topic, 0, "first");
        await recorder.NextAsync();

        // act
        await broker.Kafka.PauseAsync();

        try
        {
            release.SetResult();
            // Long enough for a commit to be due while the broker is away.
            await Task.Delay(TimeSpan.FromSeconds(12), TestToken);
        }
        finally
        {
            await broker.Kafka.UnpauseAsync();
        }

        await broker.Kafka.ProduceAsync(bus, topic, 0, "second");
        var second = await recorder.NextAsync();
        await StreamBus.WaitUntilAsync(() => broker.Kafka.GetCommitted(topic, topic) == 2);

        // assert
        Assert.Equal("second", second.Name);
        Assert.Equal(2, recorder.All.Count);
    }

    [Fact]
    public async Task Commit_Should_NotStopThePolling_When_TheBrokerIsAway()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorder = new StreamRecorder
        {
            Handle = async delivery =>
            {
                if (delivery.Offset is 10)
                {
                    await first.Task;
                }
                else if (delivery.Offset is 20)
                {
                    await second.Task;
                }
            }
        };
        await using var bus = await StreamBus.StartAsync(
            broker.Kafka.BootstrapServers,
            topic,
            topic,
            recorder);
        // More than the buffer holds.
        await broker.Kafka.ProduceAsync(
            bus,
            topic,
            0,
            Enumerable.Range(0, 100).Select(i => i.ToString().PadRight(900 * 1024, 'x')));
        // Blocked at offset 10 with a full buffer.
        await recorder.NextAsync(11);
        await StreamBus.WaitUntilAsync(() => bus.Processor().GetAssignment(0) is { IsPaused: true });
        var assignment = bus.Processor().GetAssignment(0)!;
        bool resumed;

        // act
        await broker.Kafka.PauseAsync();

        try
        {
            // A position to commit, and long enough for the commit to be due.
            first.SetResult();
            await Task.Delay(TimeSpan.FromSeconds(7), TestToken);

            // The buffer runs empty, and only the polling thread can read the partition again.
            second.SetResult();
            await StreamBus.WaitUntilAsync(() => assignment.Finished >= 60);
            await Task.Delay(TimeSpan.FromSeconds(1), TestToken);
            resumed = !assignment.IsPaused;
        }
        finally
        {
            await broker.Kafka.UnpauseAsync();
        }

        // assert
        Assert.True(resumed);
    }

    [Fact]
    public async Task StopAsync_Should_EndPromptly_When_TheBrokerIsAway()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorder = new StreamRecorder
        {
            Handle = async delivery =>
            {
                if (delivery.Name == "finished")
                {
                    await release.Task;
                    return;
                }

                await Task.Delay(Timeout.Infinite, delivery.CancellationToken);
            }
        };
        await using var bus = await StreamBus.StartAsync(
            broker.Kafka.BootstrapServers,
            topic,
            topic,
            recorder);
        await broker.Kafka.ProduceAsync(bus, topic, 0, "finished", "running");
        await recorder.NextAsync();

        // Both records must be read before the broker goes away.
        await StreamBus.WaitUntilAsync(() => bus.Processor().GetAssignment(0)!.NextOffset == 2);
        var watch = new Stopwatch();

        // act
        await broker.Kafka.PauseAsync();

        try
        {
            // Finished while the broker is away, so the stop has a position that cannot be stored.
            release.SetResult();
            await recorder.NextAsync();
            watch.Start();

            try
            {
                // Bounded, so that a stop that never ends fails the test.
                await bus.Runtime
                    .StopAsync(new CancellationToken(canceled: true))
                    .AsTask()
                    .WaitAsync(TimeSpan.FromSeconds(60), TestToken);
            }
            catch (OperationCanceledException)
            {
                // The stop gave up on what was still running.
            }

            watch.Stop();
        }
        finally
        {
            await broker.Kafka.UnpauseAsync();
        }

        // assert
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"The stop took {watch.Elapsed}.");
    }

    [Fact]
    public async Task StopAsync_Should_End_When_TheBrokerIsAwayAndTheTokenIsNeverCancelled()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorder = new StreamRecorder
        {
            // The second record ignores its cancellation.
            Handle = async delivery => await (delivery.Offset == 0 ? release.Task : end.Task)
        };
        await using var bus = await StreamBus.StartAsync(
            broker.Kafka.BootstrapServers,
            topic,
            topic,
            recorder);
        await broker.Kafka.ProduceAsync(bus, topic, 0, "finished", "running");
        await recorder.NextAsync();
        await StreamBus.WaitUntilAsync(() => bus.Processor().GetAssignment(0)!.NextOffset == 2);

        // act
        await broker.Kafka.PauseAsync();

        try
        {
            // Finished while the broker is away, so the stop has a position that cannot be stored.
            release.SetResult();
            await recorder.NextAsync();

            // 20 seconds for the handler, 5 for the commit and 5 to leave the group, and some slack.
            await bus.Runtime
                .StopAsync(CancellationToken.None)
                .AsTask()
                .WaitAsync(TimeSpan.FromSeconds(45), TestToken);
        }
        finally
        {
            end.SetResult();
            await broker.Kafka.UnpauseAsync();
        }
    }

    [Fact]
    public async Task Consume_Should_CancelTheHandlerAndCommitNothing_When_ThePartitionIsLost()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var again = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var recorder = new StreamRecorder
        {
            Handle = async delivery =>
            {
                if (delivery.Offset == 0)
                {
                    return;
                }

                if (Interlocked.Increment(ref attempts) > 1)
                {
                    await again.Task;
                    return;
                }

                // A handler that honors its token and returns without doing its work.
                await Task
                    .Delay(Timeout.Infinite, delivery.CancellationToken)
                    .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                cancelled.SetResult();
            }
        };
        await using var bus = await StreamBus.StartAsync(
            broker.Kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            configureTransport: transport => transport.ConfigureConsumer(c =>
            {
                c.SessionTimeoutMs = 6000;
                c.HeartbeatIntervalMs = 500;
            }));
        await broker.Kafka.ProduceAsync(bus, topic, 0, "done", "running");
        await recorder.NextAsync(2);
        await StreamBus.WaitUntilAsync(() => broker.Kafka.GetCommitted(topic, topic) == 1);

        // act
        await broker.Kafka.PauseAsync();

        try
        {
            // A partition that is given up instead would leave the handler 20 more seconds.
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(18), TestToken);
        }
        finally
        {
            await broker.Kafka.UnpauseAsync();
        }

        var redelivered = await recorder.NextAsync();
        var committed = broker.Kafka.GetCommitted(topic, topic);
        again.SetResult();

        // assert
        Assert.Equal((1L, 1L), (redelivered.Offset, committed!.Value));
    }

    [Fact]
    public async Task DeadLetter_Should_WriteOnlyTheCopyAgain_When_TheBrokerIsAway()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("away");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorder = new StreamRecorder
        {
            Handle = async _ =>
            {
                await release.Task;
                throw new InvalidOperationException();
            }
        };
        await using var bus = await StreamBus.StartAsync(
            broker.Kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            s => s.OnFailure(f => f.DeadLetter()),
            // The producer gives a copy up after this time, and not after five minutes.
            t => t.ConfigureProducer(p => p.MessageTimeoutMs = 3000));
        await broker.Kafka.ProduceAsync(bus, topic, 0, "placed");
        await recorder.NextAsync();

        // act
        await broker.Kafka.PauseAsync();
        IReadOnlyList<MessageBusHealthFailure> failures;
        long? finished;

        try
        {
            release.SetResult();
            await StreamBus.WaitUntilAsync(
                () => bus.Processor().GetPartitions().Single().Status.CopyFailure is not null);
            failures = await bus.CheckHealthAsync();
            finished = bus.Processor().GetAssignment(0)!.Finished;
        }
        finally
        {
            await broker.Kafka.UnpauseAsync();
        }

        await StreamBus.WaitUntilAsync(() => broker.Kafka.GetCommitted(topic, topic) == 1);

        // assert
        Assert.Null(finished);
        Assert.Contains(failures, f => f.Name == $"kafka/{topic}/{topic}/0");
        Assert.Single(recorder.All);
        Assert.InRange(await broker.Kafka.CountRecordsAsync($"{topic}_{topic}_error"), 1, int.MaxValue);
    }

    [Fact]
    public async Task StopAsync_Should_EndInTime_When_ACopyIsBeingWrittenAndTheBrokerIsAway()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("stop-copy");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorder = new StreamRecorder
        {
            Handle = async _ =>
            {
                await release.Task;
                throw new InvalidOperationException();
            }
        };
        await using var bus = await StreamBus.StartAsync(
            broker.Kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            s => s.OnFailure(f => f.DeadLetter()));
        await broker.Kafka.ProduceAsync(bus, topic, 0, "placed");
        await recorder.NextAsync();
        var assignment = bus.Processor().GetAssignment(0)!;

        // act
        await broker.Kafka.PauseAsync();

        try
        {
            release.SetResult();
            await StreamBus.WaitUntilAsync(() => assignment.Failure is not null);

            // A host cancels the stop after its shutdown timeout, which ends the wait for the producer.
            using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
            shutdown.CancelAfter(TimeSpan.FromSeconds(30));
            await bus.Runtime.StopAsync(shutdown.Token)
                .AsTask()
                .WaitAsync(TimeSpan.FromSeconds(45), TestToken);
        }
        finally
        {
            await broker.Kafka.UnpauseAsync();
        }

        // assert
        Assert.Null(assignment.Finished);
    }

    [Fact]
    public async Task DeadLetter_Should_CreateTheErrorTopic_When_TheBrokerWasAwayAtTheStart()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("late-error");
        var recorder = new StreamRecorder { Handle = static _ => throw new InvalidOperationException() };
        await using var bus = await StartWhileTheBrokerIsAwayAsync(topic, recorder);

        // act
        await broker.Kafka.ProduceAsync(bus, topic, 0, "placed");
        await StreamBus.WaitUntilAsync(() => broker.Kafka.GetCommitted(topic, topic) == 1);

        // assert
        Assert.Equal(1, await broker.Kafka.CountRecordsAsync($"{topic}_{topic}_error"));
    }

    [Fact]
    public async Task DeadLetter_Should_UseTheErrorTopic_When_ItExistsAndMustNotBeCreated()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("no-create");
        var errorTopic = $"{topic}_{topic}_error";
        var recorder = new StreamRecorder { Handle = static _ => throw new InvalidOperationException() };
        await using var bus = await StartWhileTheBrokerIsAwayAsync(topic, recorder);
        await broker.Kafka.CreateTopicAsync(errorTopic);

        // Either permission is enough to create a topic.
        await broker.Kafka.DenyAsync(ResourceType.Broker, "kafka-cluster", AclOperation.Create);
        await broker.Kafka.DenyAsync(ResourceType.Topic, errorTopic, AclOperation.Create);

        try
        {
            // act
            await broker.Kafka.ProduceAsync(bus, topic, 0, "placed");
            await StreamBus.WaitUntilAsync(() => broker.Kafka.GetCommitted(topic, topic) == 1);
        }
        finally
        {
            await broker.Kafka.AllowAsync(ResourceType.Broker, "kafka-cluster", AclOperation.Create);
        }

        // assert
        Assert.Equal(1, await broker.Kafka.CountRecordsAsync(errorTopic));
    }

    [Fact]
    public async Task DeadLetter_Should_WriteNoCopy_When_TheAssignmentEndsWhileTheErrorTopicIsCreated()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("late-copy");
        var errorTopic = $"{topic}_{topic}_error";
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorder = new StreamRecorder
        {
            Handle = async _ =>
            {
                await release.Task;
                throw new InvalidOperationException();
            }
        };
        await using var bus = await StartWhileTheBrokerIsAwayAsync(topic, recorder);
        await broker.Kafka.ProduceAsync(bus, topic, 0, "placed");
        await recorder.NextAsync();
        var assignment = bus.Processor().GetAssignment(0)!;

        // act
        await broker.Kafka.PauseAsync();

        try
        {
            // The copy waits for the error topic when the assignment ends.
            release.SetResult();
            await StreamBus.WaitUntilAsync(() => assignment.Failure is not null);

            // Long enough for the copy to ask for the error topic.
            await Task.Delay(TimeSpan.FromMilliseconds(500), TestToken);
            assignment.Close();
        }
        finally
        {
            await broker.Kafka.UnpauseAsync();
        }

        await StreamBus.WaitUntilAsync(() => broker.Kafka.GetPartitionCount(errorTopic) is > 0);

        // Long enough for a copy that follows the topic.
        await Task.Delay(TimeSpan.FromSeconds(3), TestToken);

        // assert
        Assert.Equal(0, await broker.Kafka.CountRecordsAsync(errorTopic));
    }

    // The stream belongs to someone else and is not provisioned, so the start needs no answer of the
    // broker. The error topic is provisioned.
    private async Task<TestBus> StartWhileTheBrokerIsAwayAsync(string topic, StreamRecorder recorder)
    {
        await broker.Kafka.CreateTopicAsync(topic);
        await broker.Kafka.PauseAsync();

        try
        {
            return await StreamBus.StartAsync(
                broker.Kafka.BootstrapServers,
                topic,
                topic,
                recorder,
                s => s.OnFailure(f => f.DeadLetter()),
                t => t.DeclareTopic(topic).AutoProvision(false));
        }
        finally
        {
            await broker.Kafka.UnpauseAsync();
        }
    }

    public sealed class Broker : IAsyncLifetime
    {
        public KafkaFixture Kafka { get; } = new();

        public ValueTask InitializeAsync() => Kafka.InitializeAsync();

        public ValueTask DisposeAsync() => Kafka.DisposeAsync();
    }
}
