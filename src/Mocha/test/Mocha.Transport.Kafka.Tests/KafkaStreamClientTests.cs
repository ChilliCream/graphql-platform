using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Confluent.Kafka;
using Mocha.Transport.Kafka.Tests.Helpers;

namespace Mocha.Transport.Kafka.Tests;

public sealed class KafkaStreamClientTests(KafkaFixture kafka)
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Close_Should_WaitForTheCallAndTurnLaterCallsAway_When_ACallIsInProgress()
    {
        // arrange
        var client = new KafkaStreamClient(
            new ConsumerBuilder<byte[]?, byte[]>(
                    new ConsumerConfig { BootstrapServers = "localhost:1", GroupId = "closing" })
                .Build());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var call = client.RunAsync(
            consumer =>
            {
                entered.SetResult();
                release.Wait();

                // Throws when the consumer was freed during the call.
                return consumer.Name;
            },
            TestToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestToken);

        // act
        var close = Task.Run(client.Close, TestToken);
        await StreamBus.WaitUntilAsync(() => client.RunAsync(static _ => 0, TestToken).IsFaulted);
        var closedDuringTheCall = await Task.WhenAny(close, Task.Delay(500, TestToken)) == close;
        release.Set();
        var name = await call;
        await close.WaitAsync(TimeSpan.FromSeconds(30), TestToken);

        // assert
        Assert.False(closedDuringTheCall);
        Assert.NotEmpty(name);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.RunAsync(static _ => 0, TestToken));
    }

    [Fact]
    public async Task Close_Should_NotWaitForTheLookup_When_TheBrokerDoesNotAnswerForTheEnd()
    {
        // arrange
        var client = new KafkaStreamClient(
            new ConsumerBuilder<byte[]?, byte[]>(
                    new ConsumerConfig { BootstrapServers = "localhost:1", GroupId = "closing" })
                .Build());
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var lookup = client.GetEndAsync(
            new TopicPartition("orders", 0),
            IsolationLevel.ReadCommitted,
            TimeSpan.FromSeconds(60),
            ended.Token);

        // act
        await Task.Run(client.Close, TestToken).WaitAsync(TimeSpan.FromSeconds(10), TestToken);
        var answeredDuringTheClose = lookup.IsCompleted;
        await ended.CancelAsync();

        // assert
        Assert.False(answeredDuringTheClose);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lookup);
    }

    [Fact]
    public async Task RunAsync_Should_LeaveNoUnobservedException_When_TheCallFailsAfterTheWaitEnded()
    {
        // arrange
        var failure = new KafkaException(ErrorCode.Local_TimedOut);
        var unobserved = false;
        void Observe(object? sender, UnobservedTaskExceptionEventArgs args)
            => unobserved |= args.Exception.InnerExceptions.Contains(failure);
        TaskScheduler.UnobservedTaskException += Observe;
        await FailACallThatWasGivenUpAsync(failure);

        // act
        await UnobservedExceptions.CollectAsync();
        TaskScheduler.UnobservedTaskException -= Observe;

        // assert
        Assert.False(unobserved);
    }

    [Fact]
    public async Task GetEndAsync_Should_LeaveNoUnobservedException_When_TheLookupFailsAfterTheWaitEnded()
    {
        // arrange
        var unobserved = new ConcurrentQueue<string>();
        void Observe(object? sender, UnobservedTaskExceptionEventArgs args)
            => unobserved.Enqueue(args.Exception.InnerException!.Message);
        TaskScheduler.UnobservedTaskException += Observe;
        var failure = await FailALookupThatWasGivenUpAsync(KafkaFixture.CreateTopicName("abandoned"));

        // act
        await UnobservedExceptions.CollectAsync();
        TaskScheduler.UnobservedTaskException -= Observe;

        // assert
        Assert.Equal(0, unobserved.Count(message => message == failure));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task FailACallThatWasGivenUpAsync(Exception failure)
    {
        var client = CreateClient();
        using var release = new ManualResetEventSlim();
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var call = client.RunAsync<int>(
            _ =>
            {
                release.Wait();
                throw failure;
            },
            waiting.Token);
        await waiting.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        release.Set();

        // Waits for the call.
        await Task.Run(client.Close, TestToken);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<string> FailALookupThatWasGivenUpAsync(string topic)
    {
        var client = CreateClient();
        var partition = new TopicPartition(topic, 0);
        var timeout = TimeSpan.FromSeconds(5);
        var givenUp = client.GetEndAsync(
            partition,
            IsolationLevel.ReadCommitted,
            timeout,
            new CancellationToken(canceled: true));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => givenUp);

        // The broker has no such topic. It answers the lookups in their order, so the first has failed
        // when the second does.
        var failure = await Assert.ThrowsAnyAsync<KafkaException>(
            () => client.GetEndAsync(partition, IsolationLevel.ReadCommitted, timeout, TestToken));
        await Task.Run(client.Close, TestToken);

        return failure.Message;
    }

    private KafkaStreamClient CreateClient()
        => new(
            new ConsumerBuilder<byte[]?, byte[]>(
                    new ConsumerConfig { BootstrapServers = kafka.BootstrapServers, GroupId = "abandoned" })
                .Build());
}
