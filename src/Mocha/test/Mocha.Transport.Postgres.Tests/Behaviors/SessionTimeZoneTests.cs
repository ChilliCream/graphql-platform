using System.Reflection;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Mocha.Transport.Postgres.Middlewares;
using Mocha.Transport.Postgres.Tasks;
using Mocha.Transport.Postgres.Tests.Helpers;
using Npgsql;
using static Mocha.MessageDeliveryKind;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public sealed class SessionTimeZoneTests(PostgresFixture fixture)
{
    private const string QueueName = "zoned";
    private const string EastOfUtc = "Europe/Berlin";
    private const string WestOfUtc = "America/New_York";
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);
    private static readonly Guid s_consumerId = Guid.NewGuid();

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(EastOfUtc)]
    [InlineData(WestOfUtc)]
    public async Task ReadMessagesAsync_Should_ReturnScheduledMessage_When_ScheduledTimeHasPassed(string timeZone)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await ZonedStore.CreateAsync(db, timeZone);
        await store.Messages.SendAsync(
            "{}"u8.ToArray(),
            null,
            QueueName,
            DateTimeOffset.UtcNow.AddHours(1),
            TestToken);
        await ExecuteAsync(db, "UPDATE mocha_message SET scheduled_time = now() - INTERVAL '1 minute'");

        // act
        using var batch = await store.ReadAsync();

        // assert
        Assert.Single(batch.Messages);
    }

    [Theory]
    [InlineData(EastOfUtc)]
    [InlineData(WestOfUtc)]
    public async Task ReadMessagesAsync_Should_ReturnNothing_When_ScheduledTimeIsAhead(string timeZone)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await ZonedStore.CreateAsync(db, timeZone);
        await store.Messages.SendAsync(
            "{}"u8.ToArray(),
            null,
            QueueName,
            DateTimeOffset.UtcNow.AddHours(1),
            TestToken);

        // act
        using var batch = await store.ReadAsync();

        // assert
        Assert.Empty(batch.Messages);
    }

    [Theory]
    [InlineData(EastOfUtc)]
    [InlineData(WestOfUtc)]
    public async Task ReadMessagesAsync_Should_ReturnReleasedMessage_When_BackoffHasElapsed(string timeZone)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await ZonedStore.CreateAsync(db, timeZone);
        await store.SendAndReleaseAsync();
        await ExecuteAsync(db, "UPDATE mocha_message SET last_delivered = now() - INTERVAL '1 minute'");

        // act
        using var batch = await store.ReadAsync();

        // assert
        var message = Assert.Single(batch.Messages);
        Assert.Equal(2, message.DeliveryCount);
    }

    [Theory]
    [InlineData(EastOfUtc)]
    [InlineData(WestOfUtc)]
    public async Task ReadMessagesAsync_Should_ReturnNothing_When_BackoffHasNotElapsed(string timeZone)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await ZonedStore.CreateAsync(db, timeZone);
        await store.SendAndReleaseAsync();
        await ExecuteAsync(db, "UPDATE mocha_message SET last_delivered = now(), delivery_count = 9");

        // act
        using var batch = await store.ReadAsync();

        // assert
        Assert.Empty(batch.Messages);
    }

    [Theory]
    [InlineData(EastOfUtc)]
    [InlineData(WestOfUtc)]
    public async Task ReadMessagesAsync_Should_ReturnNothing_When_MessageHasExpired(string timeZone)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await ZonedStore.CreateAsync(db, timeZone);
        await store.Messages.SendAsync("{}"u8.ToArray(), null, QueueName, null, TestToken);
        await ExecuteAsync(db, "UPDATE mocha_message SET expiration_time = now() - INTERVAL '1 minute'");

        // act
        using var batch = await store.ReadAsync();

        // assert
        Assert.Empty(batch.Messages);
    }

    [Theory]
    [InlineData(EastOfUtc)]
    [InlineData(WestOfUtc)]
    public async Task ReadMessagesAsync_Should_ReturnMessage_When_ExpirationIsAhead(string timeZone)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await ZonedStore.CreateAsync(db, timeZone);
        await store.Messages.SendAsync("{}"u8.ToArray(), null, QueueName, null, TestToken);
        await ExecuteAsync(db, "UPDATE mocha_message SET expiration_time = now() + INTERVAL '1 hour'");

        // act
        using var batch = await store.ReadAsync();

        // assert
        Assert.Single(batch.Messages);
    }

    [Theory]
    [InlineData(EastOfUtc)]
    [InlineData(WestOfUtc)]
    public async Task ReadMessagesAsync_Should_StampLeaseWithCurrentInstant_When_MessageIsRead(string timeZone)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await ZonedStore.CreateAsync(db, timeZone);
        await store.Messages.SendAsync("{}"u8.ToArray(), null, QueueName, null, TestToken);
        var before = await ReadClockAsync(db);

        // act
        using var batch = await store.ReadAsync();

        // assert
        var after = await ReadClockAsync(db);
        var lastDelivered = await ReadInstantAsync(db, "SELECT last_delivered FROM mocha_message");
        Assert.InRange(lastDelivered, before, after);
    }

    [Theory]
    [InlineData(EastOfUtc)]
    [InlineData(WestOfUtc)]
    public async Task SendAsync_Should_StampSentTimeWithCurrentInstant_When_MessageIsInserted(string timeZone)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await ZonedStore.CreateAsync(db, timeZone);
        var before = await ReadClockAsync(db);

        // act
        await store.Messages.SendAsync("{}"u8.ToArray(), null, QueueName, null, TestToken);

        // assert
        var after = await ReadClockAsync(db);
        var sentTime = await ReadInstantAsync(db, "SELECT sent_time FROM mocha_message");
        Assert.InRange(sentTime, before, after);
        using var batch = await store.ReadAsync();
        Assert.Equal(sentTime, new DateTimeOffset(batch.Messages[0].SentTime, TimeSpan.Zero));
    }

    [Theory]
    [InlineData(EastOfUtc)]
    [InlineData(WestOfUtc)]
    public async Task GetNextWakeUpAsync_Should_ReturnRemainingBackoff_When_MessageWasReleased(string timeZone)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await ZonedStore.CreateAsync(db, timeZone);
        var before = await ReadClockAsync(db);
        await store.SendAndReleaseAsync();

        // act
        var next = await store.Messages.GetNextWakeUpAsync(QueueName, [], TestToken);

        // assert
        var elapsed = await ReadClockAsync(db) - before;
        var backoff = TimeSpan.FromSeconds(2);
        Assert.Null(next.ScheduledTime);
        Assert.NotNull(next.Backoff);
        Assert.InRange(next.Backoff.Value, backoff - elapsed, backoff);
    }

    [Theory]
    [InlineData(EastOfUtc)]
    [InlineData(WestOfUtc)]
    public async Task GetNextWakeUpAsync_Should_ReturnNothing_When_ScheduledMessageHasExpired(string timeZone)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await ZonedStore.CreateAsync(db, timeZone);
        await store.Messages.SendAsync(
            "{}"u8.ToArray(),
            null,
            QueueName,
            DateTimeOffset.UtcNow.AddMinutes(10),
            TestToken);
        await ExecuteAsync(db, "UPDATE mocha_message SET expiration_time = now() - INTERVAL '1 minute'");

        // act
        var next = await store.Messages.GetNextWakeUpAsync(QueueName, [], TestToken);

        // assert
        Assert.Equal(default, next);
    }

    [Theory]
    [InlineData(EastOfUtc)]
    [InlineData(WestOfUtc)]
    public async Task GetNextWakeUpAsync_Should_ReturnScheduledTime_When_ExpirationIsAhead(string timeZone)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await ZonedStore.CreateAsync(db, timeZone);
        var scheduledTime = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 600);
        await store.Messages.SendAsync("{}"u8.ToArray(), null, QueueName, scheduledTime, TestToken);
        await ExecuteAsync(db, "UPDATE mocha_message SET expiration_time = now() + INTERVAL '1 hour'");

        // act
        var next = await store.Messages.GetNextWakeUpAsync(QueueName, [], TestToken);

        // assert
        Assert.Equal(new PostgresNextWakeUp(scheduledTime, null), next);
    }

    [Theory]
    [InlineData(EastOfUtc)]
    [InlineData(WestOfUtc)]
    public async Task OrphanedMessageCleanup_Should_ReleaseLease_When_LeaseIsOlderThanLockTimeout(string timeZone)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await ZonedStore.CreateAsync(db, timeZone);
        await store.Messages.SendAsync("{}"u8.ToArray(), null, QueueName, null, TestToken);
        using var batch = await store.ReadAsync();
        await ExecuteAsync(db, "UPDATE mocha_message SET last_delivered = now() - INTERVAL '6 minutes'");

        // act
        await store.RunOrphanedMessageCleanupAsync();

        // assert
        Assert.Equal(0, await CountLeasedMessagesAsync(db));
    }

    [Theory]
    [InlineData(EastOfUtc)]
    [InlineData(WestOfUtc)]
    public async Task OrphanedMessageCleanup_Should_KeepLease_When_LeaseIsYoungerThanLockTimeout(string timeZone)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await ZonedStore.CreateAsync(db, timeZone);
        await store.Messages.SendAsync("{}"u8.ToArray(), null, QueueName, null, TestToken);
        using var batch = await store.ReadAsync();
        await ExecuteAsync(db, "UPDATE mocha_message SET last_delivered = now() - INTERVAL '1 minute'");

        // act
        await store.RunOrphanedMessageCleanupAsync();

        // assert
        Assert.Equal(1, await CountLeasedMessagesAsync(db));
    }

    [Theory]
    [InlineData(EastOfUtc)]
    [InlineData(WestOfUtc)]
    public async Task PublishAsync_Should_HoldScheduledMessageUntilDue_When_SessionTimeZoneIsNotUtc(string timeZone)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var probe = new HandlerProbe();
        var observer = new SettlementObserver();
        await using var bus = await CreateBusAsync(db, timeZone, probe, observer, failures: 0);
        using var scope = bus.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await messageBus.PublishAsync(
            new Work("scheduled"),
            new PublishOptions { ScheduledTime = DateTimeOffset.UtcNow.AddHours(1) },
            TestToken);
        await messageBus.PublishAsync(new Work("immediate"), TestToken);
        var first = await probe.NextAsync();
        Assert.Equal(Acknowledged, await observer.NextSettlementAsync());
        var pending = await ReadDeliveryCountsAsync(db);
        await ExecuteAsync(
            db,
            $"""
            UPDATE mocha_message SET scheduled_time = now() - INTERVAL '1 minute';
            SELECT pg_notify('mocha_queue_changed', '{QueueName}');
            """);
        var second = await probe.NextAsync();

        // assert
        Assert.Equal("immediate", first);
        Assert.Equal([0], pending);
        Assert.Equal("scheduled", second);
    }

    [Theory]
    [InlineData(EastOfUtc)]
    [InlineData(WestOfUtc)]
    public async Task PublishAsync_Should_HoldReleasedMessageUntilBackoffElapses_When_SessionTimeZoneIsNotUtc(
        string timeZone)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var probe = new HandlerProbe();
        var observer = new SettlementObserver();
        await using var bus = await CreateBusAsync(db, timeZone, probe, observer, failures: 1);
        await ExecuteAsync(
            db,
            """
            CREATE FUNCTION hold_released_message() RETURNS trigger AS $$
            BEGIN
                IF OLD.consumer_id IS NOT NULL AND NEW.consumer_id IS NULL THEN
                    NEW.last_delivered := now() + INTERVAL '1 hour';
                END IF;
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER hold_released_message BEFORE UPDATE ON mocha_message
            FOR EACH ROW EXECUTE FUNCTION hold_released_message();
            """);
        using var scope = bus.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await messageBus.PublishAsync(new Work("released"), TestToken);
        var released = await observer.NextSettlementAsync();
        await messageBus.PublishAsync(new Work("immediate"), TestToken);
        var first = await probe.NextAsync();
        Assert.Equal(Acknowledged, await observer.NextSettlementAsync());
        var pending = await ReadDeliveryCountsAsync(db);
        await ExecuteAsync(
            db,
            $"""
            UPDATE mocha_message SET last_delivered = now() - INTERVAL '1 minute';
            SELECT pg_notify('mocha_queue_changed', '{QueueName}');
            """);
        var second = await probe.NextAsync();

        // assert
        Assert.Equal(Released, released);
        Assert.Equal("immediate", first);
        Assert.Equal([1], pending);
        Assert.Equal("released", second);
    }

    private static Task<TestBus> CreateBusAsync(
        DatabaseContext db,
        string timeZone,
        HandlerProbe probe,
        SettlementObserver observer,
        int failures)
    {
        var remainingFailures = failures;
        var middleware = new ReceiveMiddlewareConfiguration(
            (_, next) =>
                async context =>
                {
                    if (Interlocked.Decrement(ref remainingFailures) >= 0)
                    {
                        throw new InvalidOperationException("receive middleware failed");
                    }

                    await next(context);
                },
            "test-outside-fault");

        return new ServiceCollection()
            .AddSingleton(probe)
            .AddMessageBus()
            .AddDiagnosticEventListener(observer)
            .AddEventHandler<RecordingHandler>()
            .AddPostgres(t =>
            {
                t.ConnectionString(WithTimeZone(db.ConnectionString, timeZone));
                t.UseReceive(middleware, after: PostgresReceiveMiddlewares.Parsing.Key);
                t.Endpoint(QueueName).Handler<RecordingHandler>().MaxConcurrency(1);
            })
            .BuildTestBusAsync();
    }

    private Task<DatabaseContext> CreateDatabaseAsync()
        => fixture.CreateDatabaseAsync($"zone_{Guid.NewGuid():N}");

    private static string WithTimeZone(string connectionString, string timeZone)
        => new NpgsqlConnectionStringBuilder(connectionString) { Timezone = timeZone }.ConnectionString;

    private static async Task ExecuteAsync(DatabaseContext db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(TestToken);
    }

    private static Task<DateTimeOffset> ReadClockAsync(DatabaseContext db)
        => ReadInstantAsync(db, "SELECT clock_timestamp()");

    private static async Task<DateTimeOffset> ReadInstantAsync(DatabaseContext db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = (DateTime)(await command.ExecuteScalarAsync(TestToken))!;
        return new DateTimeOffset(value, TimeSpan.Zero);
    }

    private static async Task<long> CountLeasedMessagesAsync(DatabaseContext db)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM mocha_message WHERE consumer_id IS NOT NULL";
        return (long)(await command.ExecuteScalarAsync(TestToken))!;
    }

    private static async Task<List<int>> ReadDeliveryCountsAsync(DatabaseContext db)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT delivery_count FROM mocha_message";
        await using var reader = await command.ExecuteReaderAsync(TestToken);
        var counts = new List<int>();
        while (await reader.ReadAsync(TestToken))
        {
            counts.Add(reader.GetInt32(0));
        }

        return counts;
    }

    public sealed record Work(string Id);

    public sealed class HandlerProbe
    {
        private readonly Channel<string> _handled = Channel.CreateUnbounded<string>();

        public void Record(string id) => _handled.Writer.TryWrite(id);

        public Task<string> NextAsync()
            => _handled.Reader.ReadAsync(TestToken).AsTask().WaitAsync(s_timeout, TestToken);
    }

    public sealed class RecordingHandler(HandlerProbe probe) : IEventHandler<Work>
    {
        public ValueTask HandleAsync(Work message, CancellationToken cancellationToken)
        {
            probe.Record(message.Id);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SettlementObserver : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly Channel<MessageDeliveryKind> _settlements = Channel.CreateUnbounded<MessageDeliveryKind>();

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind is Acknowledged or Released or SettlementFailed or SettlementSkipped)
            {
                _settlements.Writer.TryWrite(delivery.Kind);
            }
        }

        public Task<MessageDeliveryKind> NextSettlementAsync()
            => _settlements.Reader.ReadAsync(TestToken).AsTask().WaitAsync(s_timeout, TestToken);
    }

    private sealed class ZonedStore(PostgresConnectionManager connectionManager, PostgresSchemaOptions schemaOptions)
        : IAsyncDisposable
    {
        public PostgresMessageStore Messages { get; } =
            new(connectionManager, schemaOptions, TimeProvider.System);

        public static async Task<ZonedStore> CreateAsync(DatabaseContext db, string timeZone)
        {
            var schemaOptions = new PostgresSchemaOptions();
            var connectionManager = new PostgresConnectionManager(
                WithTimeZone(db.ConnectionString, timeZone),
                schemaOptions,
                NullLogger<PostgresConnectionManager>.Instance);
            await connectionManager.EnsureMigratedAsync(TestToken);
            await ExecuteAsync(db, $"INSERT INTO mocha_queue (name) VALUES ('{QueueName}')");
            return new ZonedStore(connectionManager, schemaOptions);
        }

        public Task<PostgresMessageBatch> ReadAsync()
            => Messages.ReadMessagesAsync(10, QueueName, s_consumerId, TestToken);

        public async Task SendAndReleaseAsync()
        {
            await Messages.SendAsync("{}"u8.ToArray(), null, QueueName, null, TestToken);
            using var batch = await ReadAsync();
            await Messages.ReleaseMessageAsync(batch.Messages[0].TransportMessageId, TestToken);
        }

        public Task RunOrphanedMessageCleanupAsync()
        {
            var task = new OrphanedMessageCleanupTask(connectionManager, schemaOptions, NullLogger.Instance);
            var execute = typeof(OrphanedMessageCleanupTask).GetMethod(
                "ExecuteAsync",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            return (Task)execute.Invoke(task, [TestToken])!;
        }

        public ValueTask DisposeAsync() => connectionManager.DisposeAsync();
    }
}
