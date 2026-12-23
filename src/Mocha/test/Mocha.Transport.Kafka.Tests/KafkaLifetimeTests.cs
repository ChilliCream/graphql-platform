using System.Runtime.CompilerServices;
using System.Text;
using Confluent.Kafka;
using Microsoft.Extensions.Logging.Abstractions;
using Mocha.Transport.Kafka.Tests.Helpers;

namespace Mocha.Transport.Kafka.Tests;

/// <summary>
/// The clients are native code, so a call into a freed client ends the test process.
/// </summary>
public sealed class KafkaLifetimeTests(KafkaFixture kafka)
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SendAsync_Should_Throw_When_BusIsDisposed()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var bus = await TestBus.StartAsync(kafka.BootstrapServers, t => t.DeclareTopic(topic));
        var messageBus = bus.Bus;
        await messageBus.SendAsync(new LifetimeCommand("before"), To(topic), TestToken);
        await bus.DisposeAsync();

        // act
        var send = () => messageBus.SendAsync(new LifetimeCommand("after"), To(topic), TestToken).AsTask();

        // assert
        await Assert.ThrowsAsync<ObjectDisposedException>(() => send().WaitAsync(s_timeout, TestToken));
    }

    [Fact]
    public async Task DisposeAsync_Should_FailEveryPublisher_When_ThreadsKeepPublishing()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var failures = new HashSet<Type>();

        // act
        for (var round = 0; round < 10; round++)
        {
            var bus = await TestBus.StartAsync(kafka.BootstrapServers, t => t.DeclareTopic(topic));
            failures.UnionWith(await DisposeWhilePublishingAsync(bus, () => topic));
        }

        // assert
        Assert.Equal([typeof(ObjectDisposedException)], failures);
    }

    [Fact]
    public async Task DisposeAsync_Should_FailEveryPublisher_When_ThreadsKeepCreatingTopics()
    {
        // arrange
        var failures = new HashSet<Type>();

        // act
        for (var round = 0; round < 5; round++)
        {
            var bus = await TestBus.StartAsync(kafka.BootstrapServers);
            failures.UnionWith(
                await DisposeWhilePublishingAsync(bus, () => KafkaFixture.CreateTopicName()));
        }

        // assert
        Assert.Equal([typeof(ObjectDisposedException)], failures);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposeAsync_Should_Finish_When_PublisherBlocksAfterItsPublishFailed(
        bool autoProvision)
    {
        // arrange
        var bus = await TestBus.StartAsync("localhost:1", t => t.AutoProvision(autoProvision));
        var messageBus = bus.Bus;
        using var disposed = new ManualResetEventSlim();
        var publisher = Task.Run(
            async () =>
            {
                try
                {
                    await messageBus.SendAsync(new LifetimeCommand("pending"), TestToken);
                }
                catch (ObjectDisposedException)
                {
                    // Keeps the thread that resumed the publisher, as a busy caller does.
                    disposed.Wait(s_timeout, TestToken);
                }
            },
            TestToken);
        await Task.Delay(TimeSpan.FromMilliseconds(300), TestToken);

        // act
        var disposal = Task.Run(() => bus.DisposeAsync().AsTask(), TestToken);

        // assert
        await disposal.WaitAsync(TimeSpan.FromSeconds(10), TestToken);
        disposed.Set();
        await publisher.WaitAsync(s_timeout, TestToken);
    }

    [Fact]
    public async Task StopAsync_Should_CompletePendingPublishes_When_ProducerStillHoldsThem()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await using var bus = await TestBus.StartAsync(
            kafka.BootstrapServers,
            t => t.ConfigureProducer(p => p.LingerMs = 60_000).DeclareTopic(topic));
        var publishes = Enumerable
            .Range(0, 10)
            .Select(i => bus.Bus.SendAsync(new LifetimeCommand($"{i}"), To(topic), TestToken).AsTask())
            .ToArray();

        // act
        await bus.Runtime.StopAsync(TestToken).AsTask().WaitAsync(s_timeout, TestToken);

        // assert
        await Task.WhenAll(publishes).WaitAsync(TimeSpan.FromSeconds(10), TestToken);
        Assert.Equal(10, kafka.Consume(topic, 10).Count);
    }

    [Fact]
    public async Task DisposeAsync_Should_EndStop_When_StopWaitsForUnreachableBroker()
    {
        // arrange
        await using var bus = await TestBus.StartAsync("localhost:1", t => t.AutoProvision(false));
        var publish = bus.Bus.SendAsync(new LifetimeCommand("pending"), TestToken).AsTask();
        var stop = bus.Runtime.StopAsync(TestToken).AsTask();
        await Task.Delay(TimeSpan.FromMilliseconds(300), TestToken);

        // act
        await bus.Transport.DisposeAsync().AsTask().WaitAsync(s_timeout, TestToken);

        // assert
        await stop.WaitAsync(s_timeout, TestToken);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => publish.WaitAsync(s_timeout, TestToken));
    }

    [Fact]
    public async Task SendAsync_Should_WriteNoRecord_When_TokenIsCancelled()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await using var bus = await TestBus.StartAsync(kafka.BootstrapServers, t => t.DeclareTopic(topic));
        var cancelled = new CancellationToken(canceled: true);

        // act
        var exception = await Record.ExceptionAsync(
            async () => await bus.Bus.SendAsync(new LifetimeCommand("cancelled"), To(topic), cancelled));
        await bus.Bus.SendAsync(new LifetimeCommand("sent"), To(topic), TestToken);

        // assert
        Assert.IsAssignableFrom<OperationCanceledException>(exception);
        Assert.Equal(
            """{"Text":"sent"}""",
            Encoding.UTF8.GetString(kafka.Consume(topic, 1)[0].Message.Value));
    }

    [Fact]
    public async Task CloseAsync_Should_WaitForTheCall_When_AThreadIsInsideTheClient()
    {
        // arrange
        var client = new KafkaClient(
            new ProducerConfig { BootstrapServers = "localhost:1" },
            NullLogger.Instance,
            TimeProvider.System,
            replacedError: null);
        client.TryProduce("topic", new Message<byte[]?, byte[]> { Value = [] }, TestToken, out _);
        // No broker answers, so the flush stays inside the client until its timeout.
        var flush = Task.Factory.StartNew(
            () => client.TryFlush(TimeSpan.FromSeconds(3), out _),
            TestToken,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        await Task.Delay(TimeSpan.FromMilliseconds(500), TestToken);

        // act
        var close = client.CloseAsync(new CancellationToken(canceled: true));
        await Task.Delay(TimeSpan.FromMilliseconds(500), TestToken);
        var closedDuringTheCall = close.IsCompleted;

        // assert
        Assert.False(closedDuringTheCall);
        Assert.True(await flush);
        await close.WaitAsync(s_timeout, TestToken);
        Assert.False(client.TryFlush(TimeSpan.Zero, out _));
    }

    [Fact]
    public async Task CloseAsync_Should_NotAbandonRecords_When_BrokerAnswersThem()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await using var bus = await TestBus.StartAsync(kafka.BootstrapServers, t => t.DeclareTopic(topic));
        var client = new KafkaClient(
            new ProducerConfig { BootstrapServers = kafka.BootstrapServers, LingerMs = 60_000 },
            NullLogger.Instance,
            TimeProvider.System,
            replacedError: null);
        client.TryProduce(topic, new Message<byte[]?, byte[]> { Value = [] }, TestToken, out var delivery);

        // act
        await client.CloseAsync(TestToken).WaitAsync(s_timeout, TestToken);

        // assert
        Assert.False(client.Abandoned.IsCancellationRequested);
        var result = await delivery!.WaitAsync(s_timeout, TestToken);
        Assert.Equal(PersistenceStatus.Persisted, result.Status);
    }

    [Fact]
    public async Task TopicExistsAsync_Should_LeaveNoUnobservedException_When_ItFailsAfterTheWaitEnded()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("abandoned");
        var unobserved = false;
        void Observe(object? sender, UnobservedTaskExceptionEventArgs args)
            => unobserved |= args.Exception.InnerException!.Message.Contains(topic);
        TaskScheduler.UnobservedTaskException += Observe;
        await using var dispatcher = new KafkaDispatcher(
            new ProducerConfig { BootstrapServers = kafka.BootstrapServers },
            NullLogger.Instance,
            TimeProvider.System);
        await FailARequestThatWasGivenUpAsync(dispatcher, topic);

        // act
        await UnobservedExceptions.CollectAsync();
        TaskScheduler.UnobservedTaskException -= Observe;

        // assert
        Assert.False(unobserved);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task FailARequestThatWasGivenUpAsync(KafkaDispatcher dispatcher, string topic)
    {
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        Task givenUp = dispatcher.TopicExistsAsync(topic, waiting.Token);
        await waiting.CancelAsync();

        // The broker can be faster than the cancellation, so it is not certain how this ends.
        await givenUp.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        // The broker has no such topic, and has answered the first request when it answers the second.
        await dispatcher.TopicExistsAsync(topic, TestToken);
    }

    /// <summary>
    /// Disposes the bus while eight writers publish, and returns how their publishes failed.
    /// </summary>
    private static async Task<IEnumerable<Type>> DisposeWhilePublishingAsync(TestBus bus, Func<string> topic)
    {
        var messageBus = bus.Bus;
        var disposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writers = Enumerable
            .Range(0, 8)
            .Select(_ => Task.Run(
                () => PublishUntilAsync(messageBus, topic, disposal.Task),
                TestToken))
            .ToArray();
        await Task.Delay(TimeSpan.FromMilliseconds(100), TestToken);

        await bus.DisposeAsync().AsTask().WaitAsync(s_timeout, TestToken);
        disposal.SetResult();

        return (await Task.WhenAll(writers).WaitAsync(s_timeout, TestToken)).SelectMany(f => f);
    }

    /// <summary>
    /// Publishes until the bus is disposed, also after a publish has failed. Several publishes are in
    /// flight, so that the writer is often inside a call to the client.
    /// </summary>
    private static async Task<HashSet<Type>> PublishUntilAsync(
        IMessageBus messageBus,
        Func<string> topic,
        Task disposal)
    {
        var pending = new Queue<Task>();
        var failures = new HashSet<Type>();

        while (!disposal.IsCompleted || pending.Count > 0)
        {
            if (!disposal.IsCompleted && pending.Count < 16)
            {
                pending.Enqueue(
                    messageBus.SendAsync(new LifetimeCommand("race"), To(topic()), TestToken).AsTask());
                continue;
            }

            try
            {
                await pending.Dequeue();
            }
            catch (Exception ex)
            {
                failures.Add(ex.GetType());
            }
        }

        return failures;
    }

    private static SendOptions To(string topic) => new() { Endpoint = new Uri("kafka:t/" + topic) };

    public sealed record LifetimeCommand(string Text);
}
