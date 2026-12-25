using System.Collections.Concurrent;
using System.Text;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore;
using Mocha.Inbox;
using Mocha.Transport.Kafka.Tests.Helpers;

namespace Mocha.Transport.Kafka.Tests;

/// <summary>
/// Batch handlers on a stream. Every test uses a group with the name of its topic.
/// </summary>
public sealed class KafkaStreamBatchTests(KafkaFixture kafka, PostgresFixture postgres)
    : IClassFixture<PostgresFixture>
{
    // No test waits for it: a batch with this timeout runs only for another reason.
    private static readonly TimeSpan s_never = TimeSpan.FromHours(1);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Consume_Should_HandOverFullBatches_When_ManyRecordsAreWaiting()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("throughput");
        await kafka.CreateTopicAsync(topic);
        var batches = new Batches();
        await using var publisher = await StartPublisherAsync();
        var names = Enumerable.Range(0, 10_000).Select(i => i.ToString()).ToArray();
        await kafka.ProduceAsync(publisher, topic, 0, names);

        // act
        await using var bus = await StartAsync(topic, batches, maxBatchSize: 500, s_never);
        await StreamBus.WaitUntilAsync(() => batches.Names.Count >= names.Length);
        await bus.Runtime.StopAsync(TestToken);

        // assert
        Assert.Equal(names, batches.Names);
        Assert.Equal(
            Enumerable.Repeat((500, BatchCompletionMode.Size), 20),
            batches.All.Select(b => (b.Names.Length, b.Mode)));
        Assert.Equal(10_000, kafka.GetCommitted(topic, topic));
    }

    [Fact]
    public async Task Consume_Should_HandleOnlyTheNewRecords_When_RecordsAreReadAgainAfterACrash()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("replay");
        await kafka.CreateTopicAsync(topic);
        var connectionString = await CreateInboxDatabaseAsync();
        var batches = new Batches();
        await using var publisher = await StartPublisherAsync();
        await kafka.ProduceAsync(publisher, topic, 0, "0", "1", "2");
        var inbox = UseInbox(connectionString, useTransaction: true);
        await using (var first = await StartAsync(topic, batches, 3, s_never, inbox))
        {
            await StreamBus.WaitUntilAsync(() => batches.Names.Count >= 3);
            await first.Runtime.StopAsync(TestToken);
        }

        // The position of a process that crashed before it could store it.
        kafka.Commit(topic, topic, 0, 0);
        await kafka.ProduceAsync(publisher, topic, 0, "3", "4", "5");

        // act
        await using var second = await StartAsync(topic, batches, 6, s_never, inbox);
        await StreamBus.WaitUntilAsync(() => batches.All.Count >= 2);
        await second.Runtime.StopAsync(TestToken);

        // assert
        Assert.Equal(["0,1,2", "3,4,5"], batches.All.Select(b => string.Join(',', b.Names)));
        Assert.Equal(6, kafka.GetCommitted(topic, topic));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Consume_Should_RecordOnlyTheHandledRecords_When_ABatchIsSplitWithAnInbox(
        bool useTransaction)
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("split");
        await kafka.CreateTopicAsync(topic);
        var connectionString = await CreateInboxDatabaseAsync();
        var inbox = UseInbox(connectionString, useTransaction);
        var batches = new Batches { Bad = "1" };
        await using var publisher = await StartPublisherAsync();
        await kafka.ProduceAsync(publisher, topic, 0, "0", "1", "2");

        // act
        await using var bus = await StartAsync(
            topic,
            batches,
            maxBatchSize: 3,
            s_never,
            builder =>
            {
                inbox(builder);
                builder.AddResilience(p => p.On<InvalidOperationException>().DeadLetter());
            });
        await StreamBus.WaitUntilAsync(() => batches.All.Count >= 4);
        await bus.Runtime.StopAsync(TestToken);

        // assert
        await using var db = CreateInboxContext(connectionString);
        var recorded = await db.Set<InboxMessage>().Select(m => m.MessageId).ToListAsync(TestToken);
        var handled = batches.All
            .Skip(1)
            .Where(b => b.Names[0] != "1")
            .Select(b => b.MessageIds[0]);
        Assert.Equal(["0,1,2", "0", "1", "2"], batches.All.Select(b => string.Join(',', b.Names)));
        Assert.Equal(handled.Order(), recorded.Order());
        Assert.Equal(3, kafka.GetCommitted(topic, topic));
        var copy = Assert.Single(kafka.Consume($"{topic}_{topic}_error", 1));
        var faultOffset = copy.Message.Headers.GetLastBytes("fault-offset");
        Assert.Equal("1", Encoding.UTF8.GetString(faultOffset));
    }

    [Fact]
    public async Task Rebalance_Should_StartNoBatch_When_ThePartitionMovesWhileItWaits()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("handover-waiting");
        await kafka.CreateTopicAsync(topic, partitions: 2);
        var first = new Batches();
        var second = new Batches();
        await using var owner = await StartAsync(topic, first, 10, s_never);
        await kafka.ProduceAsync(owner, topic, 0, "a0", "a1", "a2");
        await kafka.ProduceAsync(owner, topic, 1, "b0", "b1", "b2");
        await StreamBus.WaitUntilAsync(
            () => owner.Processor().GetAssignment(0)?.NextOffset == 3
                && owner.Processor().GetAssignment(1)?.NextOffset == 3);

        // act
        await using var joiner = await StartAsync(topic, second, 10, TimeSpan.FromMilliseconds(200));
        await StreamBus.WaitUntilAsync(() => second.Names.Count >= 3);

        // assert
        var moved = Assert.Single(second.All);
        Assert.Empty(first.All);
        Assert.Equal([0L, 1L, 2L], moved.Offsets);
    }

    [Fact]
    public async Task Rebalance_Should_LetTheBatchEnd_When_ThePartitionMovesWhileItRuns()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("handover-running");
        await kafka.CreateTopicAsync(topic, partitions: 2);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new Batches { Handle = async _ => await release.Task };
        var second = new Batches();
        await using var owner = await StartAsync(topic, first, 3, s_never);
        await kafka.ProduceAsync(owner, topic, 0, "a0", "a1", "a2");
        await kafka.ProduceAsync(owner, topic, 1, "b0", "b1", "b2");
        await StreamBus.WaitUntilAsync(() => first.All.Count == 2);

        // act
        await using var joiner = await StartAsync(topic, second, 3, s_never);

        // The owner gives up one partition and waits for its batch.
        await StreamBus.WaitUntilAsync(
            () => owner.Processor().GetAssignment(0) is null || owner.Processor().GetAssignment(1) is null);
        var movedEarly = !second.All.IsEmpty;
        release.SetResult();
        await kafka.ProduceAsync(owner, topic, 0, "a3", "a4", "a5");
        await kafka.ProduceAsync(owner, topic, 1, "b3", "b4", "b5");
        await StreamBus.WaitUntilAsync(() => first.Names.Count + second.Names.Count >= 12);

        // assert
        Assert.False(movedEarly);
        Assert.Equal([3L, 4L, 5L], Assert.Single(second.All).Offsets);
        Assert.Equal(12, first.Names.Concat(second.Names).Distinct().Count());
    }

    [Fact]
    public async Task StopAsync_Should_LeaveTheRecords_When_ABatchWaitsForThem()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("shutdown-waiting");
        await kafka.CreateTopicAsync(topic);
        var batches = new Batches();
        await using var first = await StartAsync(topic, batches, 10, s_never);
        await kafka.ProduceAsync(first, topic, 0, "0", "1", "2");
        await StreamBus.WaitUntilAsync(() => first.Processor().GetAssignment(0)?.NextOffset == 3);

        // act
        await first.Runtime.StopAsync(TestToken);
        var handled = batches.All.Count;
        var committed = kafka.GetCommitted(topic, topic);
        await using var second = await StartAsync(topic, batches, 3, s_never);
        await StreamBus.WaitUntilAsync(() => batches.Names.Count >= 3);

        // assert
        Assert.Equal(0, handled);
        Assert.Equal(0, committed);
        Assert.Equal(["0", "1", "2"], batches.Names);
    }

    [Fact]
    public async Task StopAsync_Should_CommitTheBatch_When_ItEndsWhileTheBusStops()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("shutdown-running");
        await kafka.CreateTopicAsync(topic);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var batches = new Batches { Handle = async _ => await release.Task };
        await using var bus = await StartAsync(topic, batches, 3, s_never);
        await kafka.ProduceAsync(bus, topic, 0, "0", "1", "2");
        await StreamBus.WaitUntilAsync(() => !batches.All.IsEmpty);

        // act
        var stop = bus.Runtime.StopAsync(TestToken).AsTask();
        release.SetResult();
        await stop;

        // assert
        Assert.Equal(3, kafka.GetCommitted(topic, topic));
    }

    [Fact]
    public async Task StopAsync_Should_CommitNothingOfTheBatch_When_ItsHandlerIsCancelled()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("shutdown-cancelled");
        await kafka.CreateTopicAsync(topic);
        var batches = new Batches
        {
            // A handler that honors its token and returns without doing its work.
            Handle = static async token => await Task
                .Delay(Timeout.Infinite, token)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing)
        };
        await using var bus = await StartAsync(topic, batches, 3, s_never);
        await kafka.ProduceAsync(bus, topic, 0, "0", "1", "2");
        await StreamBus.WaitUntilAsync(() => !batches.All.IsEmpty);

        // act
        try
        {
            await bus.Runtime.StopAsync(new CancellationToken(canceled: true));
        }
        catch (OperationCanceledException)
        {
            // The stop gave up on what was still running.
        }

        // assert
        Assert.Equal(0, kafka.GetCommitted(topic, topic));
    }

    [Fact]
    public async Task Consume_Should_FailOnlyTheRecord_When_ATypeHeaderCannotBeReadInABatch()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("header");
        await kafka.CreateTopicAsync(topic);
        var batches = new Batches();
        await using var publisher = await StartPublisherAsync();
        var unreadable = publisher.CreateRecord(new StreamEvent("unreadable"));
        unreadable.Headers =
        [
            new Header(MessageHeaders.Transport.MessageType.Key, "urn:message:unknown"u8.ToArray()),
            new Header(MessageHeaders.Transport.EnclosedMessageTypes.Key, "not json"u8.ToArray())
        ];
        await kafka.ProduceAsync(publisher, topic, 0, "0", "1");
        await kafka.ProduceAsync(topic, 0, unreadable);
        await kafka.ProduceAsync(publisher, topic, 0, "3", "4");

        // act
        await using var bus = await StartAsync(
            topic,
            batches,
            maxBatchSize: 2,
            s_never,
            builder => builder.AddResilience(p => p.On<UnreadableMessageException>().DeadLetter()));
        await StreamBus.WaitUntilAsync(() => batches.Names.Count >= 4);
        await bus.Runtime.StopAsync(TestToken);

        // assert
        Assert.Equal(["0,1", "3,4"], batches.All.Select(b => string.Join(',', b.Names)));
        Assert.Equal(5, kafka.GetCommitted(topic, topic));
        var copy = Assert.Single(kafka.Consume($"{topic}_{topic}_error", 1));
        Assert.Equal("2", Encoding.UTF8.GetString(copy.Message.Headers.GetLastBytes("fault-offset")));
    }

    private Task<TestBus> StartPublisherAsync()
        => TestBus.StartAsync(
            kafka.BootstrapServers,
            configureBus: builder => builder.AddMessage<StreamEvent>(_ => { }));

    private Task<TestBus> StartAsync(
        string topic,
        Batches batches,
        int maxBatchSize,
        TimeSpan batchTimeout,
        Action<IMessageBusHostBuilder>? configureBus = null)
        => TestBus.StartAsync(
            kafka.BootstrapServers,
            transport => transport
                .Stream(topic, topic)
                .Handler<StreamEventBatchHandler>()
                .StartFrom(StreamPosition.Earliest),
            builder =>
            {
                builder.Services.AddSingleton(batches);
                builder.AddBatchHandler<StreamEventBatchHandler>(o =>
                {
                    o.MaxBatchSize = maxBatchSize;
                    o.BatchTimeout = batchTimeout;
                });
                configureBus?.Invoke(builder);
            });

    private static InboxDbContext CreateInboxContext(string connectionString)
        => new(new DbContextOptionsBuilder<InboxDbContext>().UseNpgsql(connectionString).Options);

    private async Task<string> CreateInboxDatabaseAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = CreateInboxContext(connectionString);
        await db.Database.EnsureCreatedAsync(TestToken);

        return connectionString;
    }

    private static Action<IMessageBusHostBuilder> UseInbox(
        string connectionString,
        bool useTransaction)
        => builder =>
        {
            builder.Services.AddDbContext<InboxDbContext>(o => o.UseNpgsql(connectionString));
            builder.AddEntityFramework<InboxDbContext>(ef =>
            {
                if (useTransaction)
                {
                    ef.UseTransaction();
                }

                ef.UsePostgresInbox();
            });
        };

    public sealed class InboxDbContext(DbContextOptions<InboxDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.AddPostgresInbox();
    }

    public sealed record Batch(
        string[] Names,
        BatchCompletionMode Mode,
        int Partition,
        long[] Offsets,
        string?[] MessageIds);

    public sealed class Batches
    {
        /// <summary>
        /// What the handler does with a batch. It succeeds at once by default.
        /// </summary>
        public Func<CancellationToken, ValueTask> Handle { get; set; } = static _ => default;

        /// <summary>
        /// The name of an event that no batch is handled with.
        /// </summary>
        public string? Bad { get; init; }

        public ConcurrentQueue<Batch> All { get; } = new();

        public IReadOnlyList<string> Names => [.. All.SelectMany(b => b.Names)];
    }

    public sealed class StreamEventBatchHandler(Batches batches) : IBatchEventHandler<StreamEvent>
    {
        public ValueTask HandleAsync(
            IMessageBatch<StreamEvent> batch,
            CancellationToken cancellationToken)
        {
            var records = Enumerable
                .Range(0, batch.Count)
                .Select(i => batch.GetContext(i).Features.Get<StreamRecordFeature>()!)
                .ToArray();
            batches.All.Enqueue(
                new Batch(
                    [.. batch.Select(m => m.Name)],
                    batch.CompletionMode,
                    records[0].Partition,
                    [.. records.Select(r => r.Offset)],
                    [
                        .. Enumerable
                            .Range(0, batch.Count)
                            .Select(i => batch.GetContext(i).MessageId)
                    ]));

            if (batch.Any(m => m.Name == batches.Bad))
            {
                throw new InvalidOperationException("Failed by the test.");
            }

            return batches.Handle(cancellationToken);
        }
    }
}
