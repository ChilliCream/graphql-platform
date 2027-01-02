using System.Collections.Concurrent;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.Kafka.Tests.Helpers;

namespace Mocha.Transport.Kafka.Tests;

public sealed class KafkaProducerFailureTests(KafkaFixture kafka)
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PublishAsync_Should_SucceedAgain_When_ProducerFailedFatally()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await using var bus = await StartBusAsync(topic);
        await bus.Bus.PublishAsync(new FailureEvent("before"), TestToken);

        // act
        FatalProducerError.Raise(bus.Producer);
        var failure = await Record.ExceptionAsync(
            async () => await bus.Bus.PublishAsync(new FailureEvent("during"), TestToken));
        await WaitUntilAsync(async () => (await bus.CheckHealthAsync()).Count > 0);
        var unhealthy = await bus.CheckHealthAsync();

        await WaitUntilAsync(
            async () => await Record.ExceptionAsync(
                async () => await bus.Bus.PublishAsync(new FailureEvent("after"), TestToken)) is null);

        // assert
        // The client drops the fatal flag of the error that rejects a later record.
        Assert.Equal(
            ErrorCode.ClusterAuthorizationFailed,
            Assert.IsType<ProduceException<byte[]?, byte[]>>(failure).Error.Code);
        Assert.Equal(
            new MessageBusHealthFailure(
                "kafka",
                "The producer failed with the fatal error 'ClusterAuthorizationFailed'."),
            Assert.Single(unhealthy));
        Assert.Empty(await bus.CheckHealthAsync());
    }

    [Fact]
    public async Task Producer_Should_BeCreatedWithGrowingPauses_When_ItFailsBeforeItConfirmsARecord()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var time = new PauseRecordingTimeProvider();
        await using var bus = await StartBusAsync(
            topic,
            builder => builder.Services.AddSingleton<TimeProvider>(time));

        // act
        for (var i = 0; i < 7; i++)
        {
            await FailAndWaitForNextProducerAsync(bus);
        }

        var unconfirmed = await bus.CheckHealthAsync();
        await bus.Bus.PublishAsync(new FailureEvent("confirmed"), TestToken);
        var confirmed = await bus.CheckHealthAsync();
        await FailAndWaitForNextProducerAsync(bus);

        // assert
        Assert.Equal([1, 2, 4, 8, 16, 30, 30, 1], time.Pauses.Select(p => p.TotalSeconds));
        Assert.Single(unconfirmed);
        Assert.Empty(confirmed);
    }

    [Fact]
    public async Task Producer_Should_BeHealthyAgain_When_ItRunsForThirtySecondsWithoutTraffic()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var time = new PauseRecordingTimeProvider();
        await using var bus = await StartBusAsync(
            topic,
            builder => builder.Services.AddSingleton<TimeProvider>(time));
        await FailAndWaitForNextProducerAsync(bus);
        await FailAndWaitForNextProducerAsync(bus);

        // act
        time.Advance(TimeSpan.FromSeconds(29));
        var early = await bus.CheckHealthAsync();
        time.Advance(TimeSpan.FromSeconds(1));
        var late = await bus.CheckHealthAsync();
        await FailAndWaitForNextProducerAsync(bus);

        // assert
        Assert.Single(early);
        Assert.Empty(late);
        Assert.Equal([1, 2, 1], time.Pauses.Select(p => p.TotalSeconds));
    }

    [Fact]
    public async Task PublishAsync_Should_KeepEveryConfirmedRecord_When_ProducerIsReplacedUnderLoad()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await using var bus = await StartBusAsync(
            topic,
            builder => builder.Services.AddSingleton<TimeProvider>(new PauseRecordingTimeProvider()));
        using var replaced = new CancellationTokenSource();
        var confirmed = new ConcurrentBag<string>();
        var writers = Enumerable
            .Range(0, 8)
            .Select(_ => Task.Run(
                () => PublishUntilAsync(bus.Bus, confirmed, replaced.Token),
                TestToken))
            .ToArray();

        // act
        for (var i = 0; i < 5; i++)
        {
            // The health check passes once the current producer has confirmed a record.
            await WaitUntilAsync(
                async () => !confirmed.IsEmpty && (await bus.CheckHealthAsync()).Count == 0);
            await FailAndWaitForNextProducerAsync(bus);
        }

        await replaced.CancelAsync();
        var failures = await Task.WhenAll(writers).WaitAsync(TimeSpan.FromSeconds(30), TestToken);
        var written = kafka
            .Consume(topic, await kafka.CountRecordsAsync(topic))
            .Select(r => JsonSerializer.Deserialize<FailureEvent>(r.Message.Value)!.Text);

        // assert
        Assert.Equal([typeof(ProduceException<byte[]?, byte[]>)], failures.SelectMany(f => f).Distinct());
        Assert.Equal(confirmed.Order(), written.Where(confirmed.ToHashSet().Contains).Order());
    }

    /// <summary>
    /// Publishes with several publishes in flight until cancelled. It collects the texts of the
    /// confirmed events and returns how the other publishes failed.
    /// </summary>
    private static async Task<HashSet<Type>> PublishUntilAsync(
        IMessageBus messageBus,
        ConcurrentBag<string> confirmed,
        CancellationToken stop)
    {
        var pending = new Queue<(string Text, Task Publish)>();
        var failures = new HashSet<Type>();

        while (!stop.IsCancellationRequested || pending.Count > 0)
        {
            if (!stop.IsCancellationRequested && pending.Count < 16)
            {
                var text = Guid.NewGuid().ToString("N");
                var publish = messageBus.PublishAsync(new FailureEvent(text), TestToken).AsTask();
                pending.Enqueue((text, publish));
                continue;
            }

            try
            {
                var (text, publish) = pending.Dequeue();
                await publish;
                confirmed.Add(text);
            }
            catch (Exception ex)
            {
                failures.Add(ex.GetType());
            }
        }

        return failures;
    }

    private static async Task FailAndWaitForNextProducerAsync(TestBus bus)
    {
        var producer = bus.Producer;

        FatalProducerError.Raise(producer);

        await WaitUntilAsync(() => Task.FromResult(!ReferenceEquals(producer, bus.Producer)));
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        while (!await condition())
        {
            await Task.Delay(50, timeout.Token);
        }
    }

    private Task<TestBus> StartBusAsync(string topic, Action<IMessageBusHostBuilder>? configureBus = null)
        => TestBus.StartAsync(
            kafka.BootstrapServers,
            transport => transport.DeclareTopic(topic),
            builder =>
            {
                builder.AddMessage<FailureEvent>(m => m.Publish(route => route.ToKafkaTopic(topic)));
                configureBus?.Invoke(builder);
            });

    public sealed record FailureEvent(string Text);

    /// <summary>
    /// Records how long the bus waits and ends every wait at once. The time that passes for the bus
    /// only moves when the test advances it.
    /// </summary>
    private sealed class PauseRecordingTimeProvider : TimeProvider
    {
        private readonly List<TimeSpan> _pauses = [];
        private long _timestamp;

        public void Advance(TimeSpan time)
            => Interlocked.Add(ref _timestamp, (long)(time.TotalSeconds * TimestampFrequency));

        public override long GetTimestamp() => Interlocked.Read(ref _timestamp);

        public IReadOnlyList<TimeSpan> Pauses
        {
            get
            {
                lock (_pauses)
                {
                    return _pauses.ToArray();
                }
            }
        }

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period)
        {
            lock (_pauses)
            {
                _pauses.Add(dueTime);
            }

            return System.CreateTimer(callback, state, TimeSpan.Zero, period);
        }
    }
}
