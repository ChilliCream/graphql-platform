using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Mocha.Transport.Postgres.Middlewares;
using Mocha.Transport.Postgres.Tests.Helpers;
using Npgsql;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public sealed class HostClockTests(PostgresFixture fixture)
{
    private const string QueueName = "clocked";
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(2050, 0)]
    [InlineData(2050, 5_000)]
    [InlineData(2050, 7)]
    // Before the year 2000, Npgsql turns a fraction of a microsecond into the next whole one.
    [InlineData(1990, 7)]
    public async Task PublishAsync_Should_DeliverTheMessage_When_TheClockReachesTheScheduledTime(
        int year,
        long extraTicks)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var clock = new ArmingClock(StartOf(year));
        var probe = new Probe();
        await using var bus = await CreateBusAsync(db, clock, probe);
        var due = StartOf(year) + TimeSpan.FromHours(1) + TimeSpan.FromTicks(extraTicks);
        await PublishAsync(bus, "scheduled", due);
        await clock.NextArmedDelayAsync();
        var handledBefore = probe.Handled;

        // act
        clock.Advance(due - clock.GetUtcNow());

        // assert
        Assert.Equal("scheduled", await probe.NextAsync());
        Assert.Empty(handledBefore);
    }

    [Fact]
    public async Task Receive_Should_NotQueryAgain_When_TheClockStandsBeforeTheScheduledTime()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var clock = new ArmingClock(StartOf(2050));
        var probe = new Probe();
        await using var bus = await CreateBusAsync(db, clock, probe);
        await using var claims = await ClaimListener.StartAsync(db);

        // act
        await PublishAsync(bus, "scheduled", StartOf(2050).AddHours(1));
        await clock.NextArmedDelayAsync();
        // The first read of the endpoint and the one for the notification can both be counted.
        var count = await claims.CountUntilQuietAsync(limit: 5, TimeSpan.FromSeconds(1));

        // assert
        Assert.InRange(count, 0, 2);
        Assert.Empty(probe.Handled);
    }

    [Fact]
    public async Task Receive_Should_NotQueryInALoop_When_ADueMessageIsLocked()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var probe = new Probe();
        await using var bus = await CreateBusAsync(db, TimeProvider.System, probe);
        var gate = bus.Transport.ReceiveEndpoints
            .OfType<PostgresReceiveEndpoint>()
            .Single(endpoint => endpoint.Name == QueueName)
            .QueueGate;
        await gate.WaitAsync(TestToken);
        await PublishAsync(bus, "locked");
        await ExecuteAsync(
            db,
            "UPDATE mocha_message SET delivery_count = 1, last_delivered = now() - INTERVAL '1 hour'");
        await using var claims = await ClaimListener.StartAsync(db);
        await using var other = new NpgsqlConnection(db.ConnectionString);
        await other.OpenAsync(TestToken);
        await using var transaction = await other.BeginTransactionAsync(TestToken);
        await using var rowLock = new NpgsqlCommand("SELECT 1 FROM mocha_message FOR UPDATE", other);
        await rowLock.ExecuteNonQueryAsync(TestToken);

        // act
        gate.Release();
        // Shorter than the wait for a locked row, and far longer than one read takes.
        var count = await claims.CountUntilQuietAsync(limit: 10, TimeSpan.FromMilliseconds(500));
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal("locked", await probe.NextAsync());
        Assert.InRange(count, 1, 4);
    }

    [Fact]
    public async Task Receive_Should_NotQuery_When_NoPlaceIsFree()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var probe = new Probe();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var bus = await CreateBusAsync(
            db,
            TimeProvider.System,
            probe,
            transport: t => t.UseReceive(
                Hold(entered, release.Task),
                after: PostgresReceiveMiddlewares.Parsing.Key));
        await PublishAsync(bus, "first");
        await entered.Task.WaitAsync(s_timeout, TestToken);
        await using var claims = await ClaimListener.StartAsync(db);

        // act
        await PublishAsync(bus, "second");
        var count = await claims.CountUntilQuietAsync(limit: 5, TimeSpan.FromSeconds(1));
        release.SetResult();

        // assert
        Assert.Equal("first", await probe.NextAsync());
        Assert.Equal("second", await probe.NextAsync());
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task Receive_Should_NotQueryInALoop_When_ARunningMessageLosesItsLease()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var probe = new Probe();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var bus = await CreateBusAsync(
            db,
            TimeProvider.System,
            probe,
            transport: t =>
            {
                t.Endpoint(QueueName).MaxConcurrency(2);
                t.UseReceive(
                    Hold(entered, release.Task),
                    after: PostgresReceiveMiddlewares.Parsing.Key);
            });
        await PublishAsync(bus, "running");
        await entered.Task.WaitAsync(s_timeout, TestToken);
        await using var claims = await ClaimListener.StartAsync(db);

        // act
        // What the cleanup of orphaned messages does to a lease that is older than five minutes.
        await ExecuteAsync(
            db,
            $"""
            UPDATE mocha_message SET consumer_id = NULL, last_delivered = now() - INTERVAL '1 hour';
            SELECT pg_notify('mocha_queue_changed', '{QueueName}');
            """);
        // Longer than the wait for a locked row, so that a read that repeats after it is counted.
        var count = await claims.CountUntilQuietAsync(limit: 5, TimeSpan.FromSeconds(2));
        release.SetResult();

        // assert
        Assert.Equal("running", await probe.NextAsync());
        Assert.InRange(count, 1, 2);
    }

    [Fact]
    public async Task Receive_Should_RedeliverTheMessage_When_TheWakeUpIsQueriedBeforeItsReleaseEnds()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var clock = new ArmingClock(DateTimeOffset.UtcNow);
        var probe = new Probe();
        var gate = new ReleasedGate();
        var fail = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failures = 1;
        var middleware = new ReceiveMiddlewareConfiguration(
            (_, next) =>
                async context =>
                {
                    if (Interlocked.Decrement(ref failures) >= 0)
                    {
                        await fail.Task.WaitAsync(context.CancellationToken);
                        throw new InvalidOperationException("receive middleware failed");
                    }

                    await next(context);
                },
            "test-fail-once");
        await using var bus = await CreateBusAsync(
            db,
            clock,
            probe,
            builder => builder.AddDiagnosticEventListener(gate),
            t =>
            {
                t.Endpoint(QueueName).MaxConcurrency(3);
                t.UseReceive(middleware, after: PostgresReceiveMiddlewares.Parsing.Key);
            });
        // A claim stores a message that is due in three hours, and a release moves it an hour
        // closer. The endpoint arms a trigger for each when it queries the next wake-up.
        await ExecuteAsync(
            db,
            """
            CREATE FUNCTION mark_query() RETURNS trigger AS $$
            BEGIN
                IF NEW.consumer_id IS NULL THEN
                    UPDATE mocha_message SET scheduled_time = now() + INTERVAL '2 hours'
                    WHERE scheduled_time > now();
                ELSE
                    INSERT INTO mocha_message (body, headers, queue_id, scheduled_time)
                    VALUES (NEW.body, NEW.headers, NEW.queue_id, now() + INTERVAL '3 hours');
                END IF;
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER mark_query BEFORE UPDATE OF consumer_id ON mocha_message
            FOR EACH ROW EXECUTE FUNCTION mark_query();
            """);
        await PublishAsync(bus, "released");
        await clock.NextArmedDelayAsync();
        fail.SetResult();
        // The query after the release, while the message still counts as running.
        await clock.NextArmedDelayAsync();

        // act
        gate.Open();

        // assert
        Assert.Equal("released", await probe.NextAsync());
    }

    [Fact]
    public async Task PublishAsync_Should_RedeliverTheMessage_When_TheClockReachesTheRedelivery()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var start = StartOf(2050).AddTicks(4_567);
        var clock = new ArmingClock(start);
        var probe = new Probe { Failures = 1 };
        var redelivery = new RedeliveryObserver();
        await using var bus = await CreateBusAsync(
            db,
            clock,
            probe,
            builder =>
            {
                builder.AddDiagnosticEventListener(redelivery);
                builder.ConfigureMessageBus(x => x.ConfigureFeature(AddRedeliveryWithoutJitter));
            });
        await PublishAsync(bus, "redelivered");
        await probe.NextAsync();
        var due = await redelivery.DueTimeAsync();
        await clock.NextArmedDelayAsync();

        // act
        clock.Advance(due - clock.GetUtcNow());

        // assert
        Assert.Equal("redelivered", await probe.NextAsync());
        Assert.Equal(start.AddHours(1), due);
    }

    [Fact]
    public async Task PublishAsync_Should_DeliverTheMessage_When_ItIsDueOnTheHostClockOnly()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var probe = new Probe();
        await using var bus = await CreateBusAsync(db, new ArmingClock(StartOf(2050)), probe);

        // act
        await PublishAsync(bus, "due", StartOf(2040));

        // assert
        Assert.Equal("due", await probe.NextAsync());
    }

    [Fact]
    public async Task PublishAsync_Should_HoldTheMessage_When_ItIsDueOnTheDatabaseClockOnly()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var clock = new ArmingClock(StartOf(2000));
        var probe = new Probe();
        await using var bus = await CreateBusAsync(db, clock, probe);

        // act
        await PublishAsync(bus, "not due", StartOf(2010));
        await clock.NextArmedDelayAsync();
        // The read that takes the second message would take the first one too, if it were due.
        await PublishAsync(bus, "immediate");

        // assert
        Assert.Equal("immediate", await probe.NextAsync());
        Assert.Equal(1, await CountAsync(db, "scheduled_time IS NOT NULL AND delivery_count = 0"));
    }

    [Fact]
    public async Task Receive_Should_RedeliverReleasedMessage_When_BackoffElapsesWhileTheClockStands()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var clock = new ArmingClock(StartOf(2050));
        var probe = new Probe();
        var failures = 1;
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
        await using var bus = await CreateBusAsync(
            db,
            clock,
            probe,
            transport: t => t.UseReceive(middleware, after: PostgresReceiveMiddlewares.Parsing.Key));
        var started = Stopwatch.StartNew();

        // act
        await PublishAsync(bus, "released");
        var handled = await probe.NextAsync();

        // assert
        Assert.Equal("released", handled);
        Assert.InRange(started.Elapsed, TimeSpan.FromSeconds(2), s_timeout);
        Assert.Equal(StartOf(2050), clock.GetUtcNow());
    }

    [Fact]
    public async Task StopAsync_Should_DisposeTheScheduledTrigger_When_AMessageWaits()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var clock = new ArmingClock(StartOf(2050));
        var bus = await CreateBusAsync(db, clock, new Probe());
        await PublishAsync(bus, "scheduled", StartOf(2050).AddHours(1));
        await clock.NextArmedDelayAsync();
        var pending = clock.PendingTimers;

        // act
        await bus.DisposeAsync();

        // assert
        Assert.Equal(1, pending);
        Assert.Equal(0, clock.PendingTimers);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5_000)]
    [InlineData(7)]
    public async Task ReadMessagesAsync_Should_ReturnScheduledMessage_When_TheClockIsExactlyOnItsTime(
        long extraTicks)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var clock = new FakeTimeProvider(StartOf(2050));
        await using var store = await Store.CreateAsync(db, clock);
        var due = StartOf(2050) + TimeSpan.FromHours(1) + TimeSpan.FromTicks(extraTicks);
        await store.SendAsync(due);
        clock.Advance(due - StartOf(2050) - TimeSpan.FromMicroseconds(1));
        using var early = await store.ReadAsync();
        clock.Advance(TimeSpan.FromMicroseconds(1));

        // act
        using var batch = await store.ReadAsync();

        // assert
        Assert.Empty(early.Messages);
        Assert.Single(batch.Messages);
    }

    [Theory]
    [InlineData(2050, 2040, 0)]
    [InlineData(2000, 2010, 1)]
    public async Task ReadMessagesAsync_Should_JudgeExpiryByTheHostClock_When_TheClocksDisagree(
        int hostYear,
        int expirationYear,
        int expected)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await Store.CreateAsync(db, new FakeTimeProvider(StartOf(hostYear)));
        await store.SendAsync(scheduledTime: null);
        await ExecuteAsync(db, $"UPDATE mocha_message SET expiration_time = '{expirationYear}-01-01Z'");

        // act
        using var batch = await store.ReadAsync();

        // assert
        Assert.Equal(expected, batch.Messages.Count);
    }

    [Theory]
    [InlineData(2050, 2060, true)]
    [InlineData(2050, 2040, false)]
    [InlineData(2000, 2010, true)]
    public async Task GetNextWakeUpAsync_Should_JudgeExpiryByTheHostClock_When_AMessageIsScheduled(
        int hostYear,
        int expirationYear,
        bool isLive)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await Store.CreateAsync(db, new FakeTimeProvider(StartOf(hostYear)));
        var scheduledTime = StartOf(hostYear).AddHours(1);
        await store.SendAsync(scheduledTime);
        await ExecuteAsync(db, $"UPDATE mocha_message SET expiration_time = '{expirationYear}-01-01Z'");

        // act
        var next = await store.Messages.GetNextWakeUpAsync(QueueName, [], TestToken);

        // assert
        Assert.Equal(isLive ? scheduledTime : null, next.ScheduledTime);
    }

    [Fact]
    public async Task GetNextWakeUpAsync_Should_ReturnZeroBackoff_When_AScheduledMessageHasBecomeDue()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var clock = new FakeTimeProvider(StartOf(2050));
        await using var store = await Store.CreateAsync(db, clock);
        await store.SendAsync(StartOf(2050).AddHours(1));
        using var early = await store.ReadAsync();
        // The clock moves between the read of the messages and the question for the next one.
        clock.Advance(TimeSpan.FromHours(1));

        // act
        var next = await store.Messages.GetNextWakeUpAsync(QueueName, [], TestToken);

        // assert
        Assert.Empty(early.Messages);
        Assert.Equal(new PostgresNextWakeUp(null, TimeSpan.Zero), next);
    }

    private static DateTimeOffset StartOf(int year) => new(year, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // A configured redelivery has jitter, which leaves the fraction of a microsecond of the due time
    // to chance.
    private static void AddRedeliveryWithoutJitter(IFeatureCollection features)
    {
        var feature = features.GetOrSet<ExceptionPolicyFeature>();
        feature.Configure(policy => policy
            .On<InvalidOperationException>()
            .Redeliver([TimeSpan.FromHours(1)]));
        var rule = Assert.Single(feature.Rules);
        rule.Redelivery = new RedeliveryPolicyConfig
        {
            Intervals = [TimeSpan.FromHours(1)],
            Attempts = 1,
            UseJitter = false
        };
    }

    private Task<DatabaseContext> CreateDatabaseAsync()
        => fixture.CreateDatabaseAsync($"clock_{Guid.NewGuid():N}");

    private static Task<TestBus> CreateBusAsync(
        DatabaseContext db,
        TimeProvider clock,
        Probe probe,
        Action<IMessageBusHostBuilder>? configure = null,
        Action<IPostgresMessagingTransportDescriptor>? transport = null)
    {
        var builder = new ServiceCollection()
            .AddSingleton(clock)
            .AddSingleton(probe)
            .AddMessageBus()
            .AddEventHandler<RecordingHandler>();
        configure?.Invoke(builder);

        return builder
            .AddPostgres(t =>
            {
                t.ConnectionString(db.ConnectionString);
                t.Endpoint(QueueName).Handler<RecordingHandler>().MaxConcurrency(1);
                transport?.Invoke(t);
            })
            .BuildTestBusAsync();
    }

    private static async Task PublishAsync(
        TestBus bus,
        string id,
        DateTimeOffset? scheduledTime = null)
    {
        using var scope = bus.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await messageBus.PublishAsync(
            new Work(id),
            new PublishOptions { ScheduledTime = scheduledTime },
            TestToken);
    }

    // Holds every message before its consumer until the test releases it.
    private static ReceiveMiddlewareConfiguration Hold(TaskCompletionSource entered, Task released)
        => new(
            (_, next) =>
                async context =>
                {
                    entered.TrySetResult();
                    await released.WaitAsync(context.CancellationToken);
                    await next(context);
                },
            "test-hold");

    private static async Task ExecuteAsync(DatabaseContext db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(TestToken);
    }

    private static async Task<long> CountAsync(DatabaseContext db, string condition)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM mocha_message WHERE {condition}";
        return (long)(await command.ExecuteScalarAsync(TestToken))!;
    }

    public sealed record Work(string Id);

    public sealed class Probe
    {
        private readonly Channel<string> _handled = Channel.CreateUnbounded<string>();
        private readonly List<string> _all = [];
        private int _failures;

        /// <summary>
        /// The number of messages whose handler throws after it has recorded them.
        /// </summary>
        public int Failures
        {
            init => _failures = value;
        }

        public string[] Handled
        {
            get
            {
                lock (_all)
                {
                    return [.. _all];
                }
            }
        }

        public void Record(string id)
        {
            lock (_all)
            {
                _all.Add(id);
            }

            _handled.Writer.TryWrite(id);

            if (Interlocked.Decrement(ref _failures) >= 0)
            {
                throw new InvalidOperationException("handler failed");
            }
        }

        public Task<string> NextAsync()
            => _handled.Reader.ReadAsync(TestToken).AsTask().WaitAsync(s_timeout, TestToken);
    }

    public sealed class RecordingHandler(Probe probe) : IEventHandler<Work>
    {
        public ValueTask HandleAsync(Work message, CancellationToken cancellationToken)
        {
            probe.Record(message.Id);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RedeliveryObserver
        : MessagingDiagnosticEventListener
        , IMessageDeliveryObserver
    {
        private readonly TaskCompletionSource<DateTimeOffset> _dueTime =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery is { Kind: MessageDeliveryKind.Redelivered, DueTime: { } dueTime })
            {
                _dueTime.TrySetResult(dueTime);
            }
        }

        public Task<DateTimeOffset> DueTimeAsync() => _dueTime.Task.WaitAsync(s_timeout, TestToken);
    }

    /// <summary>
    /// Holds the report of a released message until the test opens it.
    /// </summary>
    private sealed class ReleasedGate
        : MessagingDiagnosticEventListener
        , IMessageDeliveryObserver
    {
        private readonly ManualResetEventSlim _open = new();

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.Released)
            {
                _open.Wait(s_timeout);
            }
        }

        public void Open() => _open.Set();
    }

    /// <summary>
    /// A clock that reports the timers that wait for at least half an hour.
    /// </summary>
    private sealed class ArmingClock(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private readonly Channel<TimeSpan> _armed = Channel.CreateUnbounded<TimeSpan>();
        private int _pendingTimers;

        /// <summary>
        /// The number of reported timers that are not disposed.
        /// </summary>
        public int PendingTimers => Volatile.Read(ref _pendingTimers);

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);

            if (dueTime < TimeSpan.FromMinutes(30))
            {
                return timer;
            }

            Interlocked.Increment(ref _pendingTimers);
            _armed.Writer.TryWrite(dueTime);
            return new PendingTimer(this, timer);
        }

        public Task<TimeSpan> NextArmedDelayAsync()
            => _armed.Reader.ReadAsync(TestToken).AsTask().WaitAsync(s_timeout, TestToken);

        private sealed class PendingTimer(ArmingClock clock, ITimer timer) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => timer.Change(dueTime, period);

            public void Dispose()
            {
                Interlocked.Decrement(ref clock._pendingTimers);
                timer.Dispose();
            }

            public ValueTask DisposeAsync()
            {
                Interlocked.Decrement(ref clock._pendingTimers);
                return timer.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// Counts the reads of the endpoint for messages, through a trigger in the database.
    /// </summary>
    private sealed class ClaimListener : IAsyncDisposable
    {
        private readonly NpgsqlConnection _connection;
        private int _count;

        private ClaimListener(NpgsqlConnection connection)
        {
            _connection = connection;
            _connection.Notification += (_, _) => _count++;
        }

        public static async Task<ClaimListener> StartAsync(DatabaseContext db)
        {
            var connection = new NpgsqlConnection(db.ConnectionString);
            await connection.OpenAsync(TestToken);
            var listener = new ClaimListener(connection);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE FUNCTION report_claim() RETURNS trigger AS $$
                BEGIN
                    IF current_query() LIKE '%eligible_messages%' THEN
                        NOTIFY message_claim;
                    END IF;
                    RETURN NULL;
                END;
                $$ LANGUAGE plpgsql;
                CREATE TRIGGER report_claim AFTER UPDATE ON mocha_message
                FOR EACH STATEMENT EXECUTE FUNCTION report_claim();
                LISTEN message_claim;
                """;
            await command.ExecuteNonQueryAsync(TestToken);
            return listener;
        }

        /// <summary>
        /// Waits until no read happens for <paramref name="quiet"/>, or <paramref name="limit"/>
        /// reads are counted.
        /// </summary>
        public async Task<int> CountUntilQuietAsync(int limit, TimeSpan quiet)
        {
            while (_count < limit && await _connection.WaitAsync(quiet, TestToken))
            {
            }

            return _count;
        }

        public ValueTask DisposeAsync() => _connection.DisposeAsync();
    }

    private sealed class Store(PostgresConnectionManager connectionManager, TimeProvider clock)
        : IAsyncDisposable
    {
        public PostgresMessageStore Messages { get; } =
            new(connectionManager, new PostgresSchemaOptions(), clock);

        public static async Task<Store> CreateAsync(DatabaseContext db, TimeProvider clock)
        {
            var connectionManager = new PostgresConnectionManager(
                db.ConnectionString,
                new PostgresSchemaOptions(),
                NullLogger<PostgresConnectionManager>.Instance);
            await connectionManager.EnsureMigratedAsync(TestToken);
            await ExecuteAsync(db, $"INSERT INTO mocha_queue (name) VALUES ('{QueueName}')");
            return new Store(connectionManager, clock);
        }

        public Task SendAsync(DateTimeOffset? scheduledTime)
            => Messages.SendAsync("{}"u8.ToArray(), null, QueueName, scheduledTime, TestToken);

        public Task<PostgresMessageBatch> ReadAsync()
            => Messages.ReadMessagesAsync(10, QueueName, Guid.NewGuid(), TestToken);

        public ValueTask DisposeAsync() => connectionManager.DisposeAsync();
    }
}
