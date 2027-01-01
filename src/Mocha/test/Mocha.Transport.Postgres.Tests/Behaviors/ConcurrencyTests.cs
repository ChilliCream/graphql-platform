using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Mocha.Transport.Postgres.Middlewares;
using Mocha.Transport.Postgres.Tests.Helpers;
using Npgsql;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public sealed class ConcurrencyTests
{
    private const string HeldQueue = "held";
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);
    private readonly PostgresFixture _fixture;

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    public ConcurrencyTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Handler_Should_LimitConcurrency_When_MaxConcurrencySetToOne()
    {
        // arrange
        var tracker = new ConcurrencyTracker();
        var recorder = new MessageRecorder();
        const int messageCount = 20;

        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await new ServiceCollection()
            .AddSingleton(tracker)
            .AddSingleton(recorder)
            .AddMessageBus()
            .AddEventHandler<SlowOrderHandler>()
            .AddPostgres(t =>
            {
                t.ConnectionString(db.ConnectionString);
                t.Endpoint("slow-ep").Handler<SlowOrderHandler>().MaxConcurrency(1).MaxBatchSize(20);
            })
            .BuildTestBusAsync();

        using var scope = bus.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        for (var i = 0; i < messageCount; i++)
        {
            await messageBus.PublishAsync(new OrderCreated { OrderId = $"ORD-{i}" }, CancellationToken.None);
        }

        // assert
        Assert.True(
            await recorder.WaitAsync(s_timeout, expectedCount: messageCount),
            $"Handler did not process all {messageCount} messages within timeout");

        Assert.Equal(1, tracker.PeakConcurrency);
    }

    [Fact]
    public async Task Handler_Should_AllowParallelism_When_MaxConcurrencyGreaterThanOne()
    {
        // arrange
        var tracker = new ConcurrencyTracker();
        var recorder = new MessageRecorder();
        const int messageCount = 20;

        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await new ServiceCollection()
            .AddSingleton(tracker)
            .AddSingleton(recorder)
            .AddMessageBus()
            .AddEventHandler<SlowOrderHandler>()
            .AddPostgres(t =>
            {
                t.ConnectionString(db.ConnectionString);
                t.Endpoint("slow-ep").Handler<SlowOrderHandler>().MaxConcurrency(5).MaxBatchSize(20);
            })
            .BuildTestBusAsync();

        using var scope = bus.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        for (var i = 0; i < messageCount; i++)
        {
            await messageBus.PublishAsync(new OrderCreated { OrderId = $"ORD-{i}" }, CancellationToken.None);
        }

        // assert
        Assert.True(
            await recorder.WaitAsync(s_timeout, expectedCount: messageCount),
            $"Handler did not process all {messageCount} messages within timeout");

        Assert.True(tracker.PeakConcurrency > 1, $"Expected parallelism > 1, but peak was {tracker.PeakConcurrency}");
        Assert.True(tracker.PeakConcurrency <= 5, $"Expected peak concurrency <= 5, but was {tracker.PeakConcurrency}");
    }

    [Fact]
    public async Task Receive_Should_HandleALaterMessage_When_AnEarlierOneIsHeld()
    {
        // arrange
        var probe = new HoldProbe();
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await CreateHeldBusAsync(db, probe, maxConcurrency: 2);
        await PublishAsync(bus, "hold-first");
        await probe.NextAsync();

        // act
        await PublishAsync(bus, "later");

        // assert
        Assert.Equal("later", await probe.NextAsync());
    }

    [Fact]
    public async Task Receive_Should_LeaveTheNextMessageUnleased_When_NoPlaceIsFree()
    {
        // arrange
        var probe = new HoldProbe();
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await CreateHeldBusAsync(db, probe, maxConcurrency: 1);

        // act
        await PublishTogetherAsync(bus, "hold-first", "hold-second");
        var first = await probe.NextAsync();

        // assert
        Assert.Equal(
            [(first, true, 1), (first == "hold-first" ? "hold-second" : "hold-first", false, 0)],
            (await ReadRowsAsync(db)).OrderByDescending(row => row.Leased));
    }

    [Fact]
    public async Task Receive_Should_ReadTheNextMessage_When_OneOfTheHeldHandlersEnds()
    {
        // arrange
        var probe = new HoldProbe();
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await CreateHeldBusAsync(db, probe, maxConcurrency: 2);
        await PublishAsync(bus, "hold-1");
        await probe.NextAsync();
        await PublishAsync(bus, "hold-2");
        await probe.NextAsync();
        await PublishAsync(bus, "third");
        var rows = await ReadRowsAsync(db);

        // act
        probe.Release("hold-1");

        // assert
        Assert.Equal("third", await probe.NextAsync());
        Assert.Equal([("hold-1", true, 1), ("hold-2", true, 1), ("third", false, 0)], rows);
    }

    [Fact]
    public async Task StopAsync_Should_ReleaseTheMessagesOfEveryRead_When_HandlersAreHeld()
    {
        // arrange
        var probe = new HoldProbe();
        await using var db = await _fixture.CreateDatabaseAsync();
        var bus = await CreateHeldBusAsync(db, probe, maxConcurrency: 3);
        await PublishAsync(bus, "hold-1");
        await probe.NextAsync();
        await PublishAsync(bus, "hold-2");
        await probe.NextAsync();

        // act
        await bus.DisposeAsync();

        // assert
        Assert.Equal([("hold-1", false, 0), ("hold-2", false, 0)], await ReadRowsAsync(db));
    }

    [Fact]
    public async Task Receive_Should_HandleAnotherMessage_When_AMessageWaitsForItsRetry()
    {
        // arrange
        var probe = new HoldProbe();
        var deliveries = new DeliveryRecorder();
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await CreateHeldBusAsync(
            db,
            probe,
            maxConcurrency: 2,
            builder =>
            {
                builder.Services.AddSingleton<TimeProvider>(new FakeTimeProvider());
                builder.Services.AddSingleton<IMessagingDiagnosticEventListener>(deliveries);
                builder.AddResilience(p => p
                    .On<InvalidOperationException>()
                    .Retry([TimeSpan.FromSeconds(15)]));
            });
        await PublishAsync(bus, "fail-first");
        await probe.NextAsync();
        await deliveries.WaitAsync(MessageDeliveryKind.Retrying, 1, TestToken);

        // act
        await PublishAsync(bus, "other");

        // assert
        Assert.Equal("other", await probe.NextAsync());
    }

    [Fact]
    public async Task Receive_Should_HandleAScheduledMessage_When_ItBecomesDueWhileAHandlerIsHeld()
    {
        // arrange
        var probe = new HoldProbe();
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await CreateHeldBusAsync(db, probe, maxConcurrency: 2);
        await PublishAsync(bus, "hold-first");
        await probe.NextAsync();

        // act
        await PublishAsync(bus, "scheduled", DateTimeOffset.UtcNow.AddSeconds(1));

        // assert
        Assert.Equal("scheduled", await probe.NextAsync());
    }

    [Fact]
    public async Task Receive_Should_RedeliverAReleasedMessage_When_BackoffEndsWhileAHandlerIsHeld()
    {
        // arrange
        var probe = new HoldProbe();
        var failures = 0;
        var middleware = new ReceiveMiddlewareConfiguration(
            (_, next) =>
                async context =>
                {
                    if (Interlocked.Decrement(ref failures) >= 0)
                    {
                        throw new InvalidOperationException("receive middleware failed");
                    }

                    await next(context);
                },
            "test-outside-fault");
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await CreateHeldBusAsync(
            db,
            probe,
            maxConcurrency: 2,
            transport: t => t.UseReceive(middleware, after: PostgresReceiveMiddlewares.Parsing.Key));
        await PublishAsync(bus, "hold-first");
        await probe.NextAsync();
        Volatile.Write(ref failures, 1);

        // act
        await PublishAsync(bus, "released");

        // assert
        Assert.Equal("released", await probe.NextAsync());
    }

    [Fact]
    public async Task Receive_Should_HandleTheMessageOnce_When_ItsLeaseIsLostWhileItRuns()
    {
        // arrange
        var probe = new HoldProbe();
        await using var db = await _fixture.CreateDatabaseAsync();
        var bus = await CreateHeldBusAsync(db, probe, maxConcurrency: 3);
        await PublishAsync(bus, "hold-first");
        await probe.NextAsync();
        await LoseLeaseAsync(db, "hold-first");

        // act
        await PublishAsync(bus, "next");
        await probe.NextAsync();
        var rows = await ReadRowsAsync(db);
        await bus.DisposeAsync();

        // assert
        Assert.Contains(("hold-first", false, 1), rows);
        Assert.Equal(["hold-first", "next"], probe.Entered);
    }

    [Fact]
    public async Task Receive_Should_LeaveARunningMessageAlone_When_ItsLeaseIsLostUpToTheDeliveryLimit()
    {
        // arrange
        var probe = new HoldProbe();
        var deliveries = new DeliveryRecorder();
        await using var db = await _fixture.CreateDatabaseAsync();
        // More places than the messages can fill, so a read of one message always ends its pass.
        await using var bus = await CreateHeldBusAsync(
            db,
            probe,
            maxConcurrency: 20,
            builder => builder.Services
                .AddSingleton<IMessagingDiagnosticEventListener>(deliveries));
        await PublishAsync(bus, "hold-first");
        await probe.NextAsync();
        var held = deliveries.Of(MessageDeliveryKind.HandlerStarted)[0].DeliveryId;

        // act
        // The delivery limit of a message is ten.
        for (var i = 0; i < 10; i++)
        {
            await LoseLeaseAsync(db, "hold-first");
            await PublishAsync(bus, $"next-{i}");
            await probe.NextAsync();
        }

        // The pass that reads this one starts after the pass for the last of them has ended.
        await PublishAsync(bus, "last");
        await probe.NextAsync();
        var row = (await ReadRowsAsync(db)).Single(r => r.OrderId == "hold-first");
        probe.Release("hold-first");
        await WaitForAcknowledgedAsync(deliveries, held);

        // assert
        Assert.Equal(("hold-first", false, 1), row);
        Assert.Empty(deliveries.Of(MessageDeliveryKind.DeadLettered));
        Assert.Single(probe.Entered, "hold-first");
        Assert.Single(deliveries.Of(MessageDeliveryKind.Acknowledged), f => f.DeliveryId == held);
    }

    [Fact]
    public async Task Receive_Should_LeaveTheLastAllowedDeliveryAlone_When_ItsLeaseIsLost()
    {
        // arrange
        var probe = new HoldProbe();
        var deliveries = new DeliveryRecorder();
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await CreateHeldBusAsync(
            db,
            probe,
            maxConcurrency: 3,
            builder => builder.Services
                .AddSingleton<IMessagingDiagnosticEventListener>(deliveries));
        await PublishAsync(bus, "hold-first");
        await probe.NextAsync();
        var held = deliveries.Of(MessageDeliveryKind.HandlerStarted)[0].DeliveryId;
        await ExecuteAsync(db, "UPDATE mocha_message SET delivery_count = max_delivery_count");
        await LoseLeaseAsync(db, "hold-first");

        // act
        await PublishAsync(bus, "next");
        await probe.NextAsync();
        // The pass that reads this one starts after the pass for the one before has ended.
        await PublishAsync(bus, "last");
        await probe.NextAsync();
        var row = (await ReadRowsAsync(db)).Single(r => r.OrderId == "hold-first");
        probe.Release("hold-first");
        await WaitForAcknowledgedAsync(deliveries, held);

        // assert
        Assert.Equal(("hold-first", false, 10), row);
        Assert.Empty(deliveries.Of(MessageDeliveryKind.DeadLettered));
        Assert.Single(probe.Entered, "hold-first");
        Assert.Single(deliveries.Of(MessageDeliveryKind.Acknowledged), f => f.DeliveryId == held);
    }

    [Fact]
    public async Task Receive_Should_NotReadTheMessage_When_ItsDeleteRunsAfterALostLease()
    {
        // arrange
        var probe = new HoldProbe();
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await CreateHeldBusAsync(db, probe, maxConcurrency: 4);
        await PublishAsync(bus, "hold-first");
        await probe.NextAsync();
        // A delete waits for the lock of the test before it locks its row.
        await ExecuteAsync(
            db,
            """
            CREATE FUNCTION block_delete() RETURNS trigger AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock_shared(1);
                RETURN NULL;
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER block_delete BEFORE DELETE ON mocha_message
            FOR EACH STATEMENT EXECUTE FUNCTION block_delete();
            """);
        await using var blocker = new NpgsqlConnection(db.ConnectionString);
        await blocker.OpenAsync(TestToken);
        await using var take = new NpgsqlCommand("SELECT pg_advisory_lock(1)", blocker);
        await take.ExecuteNonQueryAsync(TestToken);
        await LoseLeaseAsync(db, "hold-first");
        probe.Release("hold-first");
        await WaitForBlockedLockAsync(blocker);

        // act
        await PublishAsync(bus, "next");
        await probe.NextAsync();
        await PublishAsync(bus, "last");
        await probe.NextAsync();
        await using var free = new NpgsqlCommand("SELECT pg_advisory_unlock(1)", blocker);
        await free.ExecuteNonQueryAsync(TestToken);

        // assert
        Assert.Equal(["hold-first", "next", "last"], probe.Entered);
    }

    [Fact]
    public async Task Receive_Should_ReadTheMessageAgain_When_DeleteAndReleaseFailAfterALostLease()
    {
        // arrange
        var probe = new HoldProbe();
        var deliveries = new DeliveryRecorder();
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await CreateHeldBusAsync(
            db,
            probe,
            maxConcurrency: 2,
            builder => builder.Services
                .AddSingleton<IMessagingDiagnosticEventListener>(deliveries));
        await PublishAsync(bus, "hold-first");
        await probe.NextAsync();
        // The first delete and the first release fail. The move of exhausted messages does not.
        await ExecuteAsync(
            db,
            """
            CREATE SEQUENCE deletes;
            CREATE SEQUENCE releases;
            CREATE FUNCTION fail_first() RETURNS trigger AS $$
            BEGIN
                IF current_query() NOT LIKE '%exhausted%' THEN
                    IF nextval(TG_ARGV[0]::regclass) = 1 THEN
                        RAISE EXCEPTION 'settlement failed';
                    END IF;
                END IF;
                RETURN NULL;
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER fail_delete BEFORE DELETE ON mocha_message
            FOR EACH STATEMENT EXECUTE FUNCTION fail_first('deletes');
            CREATE TRIGGER fail_release BEFORE UPDATE OF error_reason ON mocha_message
            FOR EACH STATEMENT EXECUTE FUNCTION fail_first('releases');
            """);
        await LoseLeaseAsync(db, "hold-first");

        // act
        probe.Release("hold-first");
        var again = await probe.NextAsync();
        await deliveries.WaitAsync(MessageDeliveryKind.Acknowledged, 1, TestToken);

        // assert
        Assert.Equal("hold-first", again);
        Assert.Equal(2, deliveries.Of(MessageDeliveryKind.SettlementFailed).Count);
        Assert.Empty(await ReadRowsAsync(db));
    }

    [Fact]
    public async Task Receive_Should_ReadAgain_When_AReadFailedAndNoNotificationFollows()
    {
        // arrange
        var probe = new HoldProbe();
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await CreateHeldBusAsync(db, probe, maxConcurrency: 2);
        await ExecuteAsync(
            db,
            """
            CREATE SEQUENCE claims;
            CREATE FUNCTION fail_first_claim() RETURNS trigger AS $$
            BEGIN
                IF nextval('claims') = 1 THEN
                    RAISE EXCEPTION 'claim failed';
                END IF;
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER fail_first_claim BEFORE UPDATE ON mocha_message
            FOR EACH ROW EXECUTE FUNCTION fail_first_claim();
            """);

        // act
        await PublishAsync(bus, "read-again");

        // assert
        Assert.Equal("read-again", await probe.NextAsync());
    }

    [Fact]
    public async Task Receive_Should_KeepTheFirstPause_When_TheMoveOfExhaustedMessagesKeepsFailing()
    {
        // arrange
        const string firstPause = "Error in polling loop for queue held, retrying in 2s.";
        var pauses = 0;
        var logs = FakeLogging.CreateProvider<PostgresReceiveEndpoint>();
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await CreateHeldBusAsync(
            db,
            new HoldProbe(),
            maxConcurrency: 2,
            builder => builder.Services.AddLogging().AddSingleton<ILoggerProvider>(logs));
        await ExecuteAsync(
            db,
            """
            CREATE FUNCTION fail_move() RETURNS trigger AS $$
            BEGIN
                IF current_query() LIKE '%exhausted%' THEN
                    RAISE EXCEPTION 'move failed';
                END IF;
                RETURN NULL;
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER fail_move BEFORE UPDATE ON mocha_message
            FOR EACH STATEMENT EXECUTE FUNCTION fail_move();
            """);

        // act
        await ExecuteAsync(db, $"SELECT pg_notify('mocha_queue_changed', '{HeldQueue}')");
        var second = await logs.Collector.WaitForLogAsync(
            log => log.Message.StartsWith("Error in polling loop", StringComparison.Ordinal)
                && ++pauses == 2,
            s_timeout,
            TestToken);

        // assert
        Assert.Equal(firstPause, second.Message);
    }

    [Fact]
    public async Task Receive_Should_HandleMessages_When_MaxConcurrencyIsMinusOne()
    {
        // arrange
        var probe = new HoldProbe();
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await CreateHeldBusAsync(db, probe, maxConcurrency: -1);

        // act
        await PublishAsync(bus, "unlimited");

        // assert
        Assert.Equal("unlimited", await probe.NextAsync());
    }

    private static Task<TestBus> CreateHeldBusAsync(
        DatabaseContext db,
        HoldProbe probe,
        int maxConcurrency,
        Action<IMessageBusHostBuilder>? configure = null,
        Action<IPostgresMessagingTransportDescriptor>? transport = null)
    {
        var builder = new ServiceCollection()
            .AddSingleton(probe)
            .AddMessageBus()
            .AddEventHandler<HeldOrderHandler>();
        configure?.Invoke(builder);

        return builder
            .AddPostgres(t =>
            {
                t.ConnectionString(db.ConnectionString);
                t.Endpoint(HeldQueue)
                    .Handler<HeldOrderHandler>()
                    .MaxConcurrency(maxConcurrency);
                transport?.Invoke(t);
            })
            .BuildTestBusAsync();
    }

    private static async Task PublishAsync(
        TestBus bus,
        string orderId,
        DateTimeOffset? scheduledTime = null)
    {
        using var scope = bus.Provider.CreateScope();
        await scope.ServiceProvider
            .GetRequiredService<IMessageBus>()
            .PublishAsync(
                new OrderCreated { OrderId = orderId },
                new PublishOptions { ScheduledTime = scheduledTime },
                TestToken);
    }

    // The endpoint does not read while its gate is held, so its next read sees all the messages.
    private static async Task PublishTogetherAsync(TestBus bus, params string[] orderIds)
    {
        var gate = bus.Transport.ReceiveEndpoints
            .OfType<PostgresReceiveEndpoint>()
            .Single(endpoint => endpoint.Name == HeldQueue)
            .QueueGate;
        await gate.WaitAsync(TestToken);

        foreach (var orderId in orderIds)
        {
            await PublishAsync(bus, orderId);
        }

        gate.Release();
    }

    private static async Task ExecuteAsync(DatabaseContext db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestToken);
    }

    // What the cleanup of orphaned messages does to a lease that is older than five minutes.
    private static Task LoseLeaseAsync(DatabaseContext db, string orderId)
        => ExecuteAsync(
            db,
            $"""
            UPDATE mocha_message SET consumer_id = NULL, last_delivered = now() - INTERVAL '1 day'
            WHERE convert_from(body, 'UTF8')::jsonb ->> 'OrderId' = '{orderId}'
            """);

    private static Task WaitForAcknowledgedAsync(DeliveryRecorder deliveries, string? deliveryId)
        => deliveries.WaitAsync(
            facts => facts.Any(
                f => f.Kind == MessageDeliveryKind.Acknowledged && f.DeliveryId == deliveryId),
            TestToken);

    // The database reports a blocked statement to nobody, so the test looks until it sees one.
    private static async Task WaitForBlockedLockAsync(NpgsqlConnection connection)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        timeout.CancelAfter(s_timeout);
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_locks l
            JOIN pg_database d ON d.oid = l.database
            WHERE l.locktype = 'advisory' AND NOT l.granted AND d.datname = current_database()
            """,
            connection);

        while ((long)(await command.ExecuteScalarAsync(timeout.Token))! == 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
        }
    }

    private static async Task<List<(string OrderId, bool Leased, int DeliveryCount)>> ReadRowsAsync(
        DatabaseContext db)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT convert_from(body, 'UTF8')::jsonb ->> 'OrderId',
                   consumer_id IS NOT NULL,
                   delivery_count
            FROM mocha_message
            ORDER BY 1
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(TestToken);
        var rows = new List<(string OrderId, bool Leased, int DeliveryCount)>();

        while (await reader.ReadAsync(TestToken))
        {
            rows.Add((reader.GetString(0), reader.GetBoolean(1), reader.GetInt32(2)));
        }

        return rows;
    }

    /// <summary>
    /// Records the orders that enter the handler. An order whose ID starts with 'hold' stays there
    /// until it is released, and one that starts with 'fail' throws.
    /// </summary>
    public sealed class HoldProbe
    {
        private readonly Channel<string> _next = Channel.CreateUnbounded<string>();
        private readonly ConcurrentQueue<string> _entered = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _released = new();

        public IEnumerable<string> Entered => _entered;

        public async ValueTask EnterAsync(string orderId, CancellationToken cancellationToken)
        {
            _entered.Enqueue(orderId);
            _next.Writer.TryWrite(orderId);

            if (orderId.StartsWith("hold", StringComparison.Ordinal))
            {
                await Released(orderId).Task.WaitAsync(cancellationToken);
            }

            if (orderId.StartsWith("fail", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("handler failed");
            }
        }

        public Task<string> NextAsync()
            => _next.Reader.ReadAsync(TestToken).AsTask().WaitAsync(s_timeout, TestToken);

        public void Release(string orderId) => Released(orderId).TrySetResult();

        private TaskCompletionSource Released(string orderId)
            => _released.GetOrAdd(
                orderId,
                static _ => new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously));
    }

    public sealed class HeldOrderHandler(HoldProbe probe) : IEventHandler<OrderCreated>
    {
        public ValueTask HandleAsync(OrderCreated message, CancellationToken cancellationToken)
            => probe.EnterAsync(message.OrderId, cancellationToken);
    }

    public sealed class SlowOrderHandler(ConcurrencyTracker tracker, MessageRecorder recorder)
        : IEventHandler<OrderCreated>
    {
        public async ValueTask HandleAsync(OrderCreated message, CancellationToken cancellationToken)
        {
            tracker.Enter();
            try
            {
                await Task.Delay(500, cancellationToken);
            }
            finally
            {
                tracker.Exit();
                recorder.Record(message);
            }
        }
    }
}
