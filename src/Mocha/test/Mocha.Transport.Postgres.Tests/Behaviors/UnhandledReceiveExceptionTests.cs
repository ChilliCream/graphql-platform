using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.Postgres.Middlewares;
using Mocha.Transport.Postgres.Tests.Helpers;
using Npgsql;
using static Mocha.MessageDeliveryKind;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public sealed class UnhandledReceiveExceptionTests(PostgresFixture fixture)
{
    private const string QueueName = "unhandled";
    private const string MiddlewareFailure = "receive middleware failed";
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PublishAsync_Should_ReleaseMessage_When_ReceiveMiddlewareOutsideFaultThrows()
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync();
        var observer = new SettlementObserver();
        var probe = new HandlerProbe();
        var middleware = new ThrowingMiddleware(failures: 1);
        await using var bus = await CreateBusAsync<RecordingHandler>(db.ConnectionString, observer, probe, middleware);
        await HoldReleasedMessagesAsync(db.ConnectionString);

        // act
        await PublishAsync(bus, "A");
        var settlement = await observer.NextSettlementAsync();

        // assert
        Assert.Equal(Released, settlement);
        var message = Assert.Single(await ReadMessagesAsync(db.ConnectionString));
        Assert.Equal(QueueName, message.Queue);
        Assert.False(message.Leased);
        Assert.Equal(1, message.DeliveryCount);
        Assert.True(message.Delivered);
        Assert.Equal(1, message.Errors);
        Assert.Contains(MiddlewareFailure, message.ErrorReason);
        Assert.Equal(1, middleware.Attempts);
        Assert.Empty(probe.Handled);
        Assert.DoesNotContain(observer.Kinds, k => k is Acknowledged or DeadLettered or Skipped or Discarded);
    }

    [Fact]
    public async Task PublishAsync_Should_RedeliverMessage_When_ReleasedMessageIsDueAgain()
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync();
        var observer = new SettlementObserver();
        var probe = new HandlerProbe();
        var middleware = new ThrowingMiddleware(failures: 1);
        await using var bus = await CreateBusAsync<RecordingHandler>(db.ConnectionString, observer, probe, middleware);
        await PublishAsync(bus, "A");
        var first = await observer.NextSettlementAsync();

        // act
        await MakeMessagesDueAsync(db.ConnectionString);
        var second = await observer.NextSettlementAsync();

        // assert
        Assert.Equal([Released, Acknowledged], [first, second]);
        Assert.Equal(["A"], probe.Handled);
        Assert.Equal(2, middleware.Attempts);
        Assert.Empty(await ReadMessagesAsync(db.ConnectionString));
    }

    [Fact]
    public async Task PublishAsync_Should_KeepMessageQueued_When_ReceiveMiddlewareThrowsOnEveryDelivery()
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync();
        var observer = new SettlementObserver();
        var probe = new HandlerProbe();
        var middleware = new ThrowingMiddleware(failures: 3);
        await using var bus = await CreateBusAsync<RecordingHandler>(db.ConnectionString, observer, probe, middleware);
        await HoldReleasedMessagesAsync(db.ConnectionString);
        await PublishAsync(bus, "poison");
        var settlements = new List<MessageDeliveryKind> { await observer.NextSettlementAsync() };

        // act
        await MakeMessagesDueAsync(db.ConnectionString);
        settlements.Add(await observer.NextSettlementAsync());
        await MakeMessagesDueAsync(db.ConnectionString);
        settlements.Add(await observer.NextSettlementAsync());
        await PublishAsync(bus, "B");
        settlements.Add(await observer.NextSettlementAsync());

        // assert
        Assert.Equal([Released, Released, Released, Acknowledged], settlements);
        var message = Assert.Single(await ReadMessagesAsync(db.ConnectionString));
        Assert.Equal(QueueName, message.Queue);
        Assert.False(message.Leased);
        Assert.Equal(3, message.DeliveryCount);
        Assert.Equal(3, message.Errors);
        Assert.Equal(["B"], probe.Handled);
        Assert.Equal(4, middleware.Attempts);
    }

    [Fact]
    public async Task PublishAsync_Should_ReleaseMessage_When_ForwardingToErrorAndSkippedQueueFails()
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync();
        var observer = new SettlementObserver();
        var probe = new HandlerProbe();
        var middleware = new ThrowingMiddleware(failures: 0);
        await using var bus = await CreateBusAsync<FailingHandler>(db.ConnectionString, observer, probe, middleware);
        await HoldReleasedMessagesAsync(db.ConnectionString);
        await PublishAsync(bus, "A");
        await probe.Started.Task.WaitAsync(s_timeout, TestToken);
        await BlockMessageInsertsAsync(db.ConnectionString);

        // act
        probe.Continue.TrySetResult();
        var settlement = await observer.NextSettlementAsync();

        // assert
        Assert.Equal(Released, settlement);
        var message = Assert.Single(await ReadMessagesAsync(db.ConnectionString));
        Assert.Equal(QueueName, message.Queue);
        Assert.False(message.Leased);
        Assert.Equal(1, message.DeliveryCount);
        Assert.Equal(1, message.Errors);
        Assert.Contains("insert blocked", message.ErrorReason);
        Assert.Equal(["A"], probe.Handled);
        Assert.DoesNotContain(observer.Kinds, k => k is Acknowledged or DeadLettered or Skipped or Discarded);
    }

    private static Task<TestBus> CreateBusAsync<THandler>(
        string connectionString,
        SettlementObserver observer,
        HandlerProbe probe,
        ThrowingMiddleware middleware)
        where THandler : class, IEventHandler<Work>
    {
        return new ServiceCollection()
            .AddSingleton(probe)
            .AddMessageBus()
            .AddDiagnosticEventListener(observer)
            .AddEventHandler<THandler>()
            .AddPostgres(t =>
            {
                t.ConnectionString(connectionString);
                t.UseReceive(middleware.Create(), after: PostgresReceiveMiddlewares.Parsing.Key);
                t.Endpoint(QueueName).Handler<THandler>().MaxConcurrency(1);
            })
            .BuildTestBusAsync();
    }

    private static async Task PublishAsync(TestBus bus, string id)
    {
        using var scope = bus.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await messageBus.PublishAsync(new Work(id), TestToken);
    }

    private static async Task<List<QueuedMessage>> ReadMessagesAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                q.name,
                m.consumer_id IS NOT NULL,
                m.delivery_count,
                m.last_delivered IS NOT NULL,
                COALESCE(jsonb_array_length(m.error_reason), 0),
                m.error_reason::text
            FROM mocha_message m
            JOIN mocha_queue q ON q.id = m.queue_id
            """;
        await using var reader = await command.ExecuteReaderAsync(TestToken);
        var messages = new List<QueuedMessage>();
        while (await reader.ReadAsync(TestToken))
        {
            messages.Add(
                new QueuedMessage(
                    reader.GetString(0),
                    reader.GetBoolean(1),
                    reader.GetInt32(2),
                    reader.GetBoolean(3),
                    reader.GetInt32(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5)));
        }

        return messages;
    }

    private static async Task MakeMessagesDueAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            UPDATE mocha_message SET last_delivered = last_delivered - INTERVAL '3 hours';
            SELECT pg_notify('mocha_queue_changed', '{QueueName}');
            """;
        await command.ExecuteNonQueryAsync(TestToken);
    }

    private static async Task HoldReleasedMessagesAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE FUNCTION hold_released_message() RETURNS trigger AS $$
            BEGIN
                IF OLD.consumer_id IS NOT NULL AND NEW.consumer_id IS NULL THEN
                    NEW.last_delivered := (now() AT TIME ZONE 'utc') + INTERVAL '1 hour';
                END IF;
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER hold_released_message BEFORE UPDATE ON mocha_message
            FOR EACH ROW EXECUTE FUNCTION hold_released_message();
            """;
        await command.ExecuteNonQueryAsync(TestToken);
    }

    private static async Task BlockMessageInsertsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE FUNCTION block_message_insert() RETURNS trigger AS $$
            BEGIN
                RAISE EXCEPTION 'insert blocked';
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER block_message_insert BEFORE INSERT ON mocha_message
            FOR EACH ROW EXECUTE FUNCTION block_message_insert();
            """;
        await command.ExecuteNonQueryAsync(TestToken);
    }

    public sealed record Work(string Id);

    private sealed record QueuedMessage(
        string Queue,
        bool Leased,
        int DeliveryCount,
        bool Delivered,
        int Errors,
        string? ErrorReason);

    public sealed class HandlerProbe
    {
        public ConcurrentQueue<string> Handled { get; } = new();

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class RecordingHandler(HandlerProbe probe) : IEventHandler<Work>
    {
        public ValueTask HandleAsync(Work message, CancellationToken cancellationToken)
        {
            probe.Handled.Enqueue(message.Id);
            return ValueTask.CompletedTask;
        }
    }

    public sealed class FailingHandler(HandlerProbe probe) : IEventHandler<Work>
    {
        public async ValueTask HandleAsync(Work message, CancellationToken cancellationToken)
        {
            probe.Handled.Enqueue(message.Id);
            probe.Started.TrySetResult();
            await probe.Continue.Task.WaitAsync(cancellationToken);
            throw new InvalidOperationException("handler failed");
        }
    }

    private sealed class ThrowingMiddleware(int failures)
    {
        private int _attempts;

        public int Attempts => Volatile.Read(ref _attempts);

        public ReceiveMiddlewareConfiguration Create()
        {
            return new ReceiveMiddlewareConfiguration(
                (_, next) =>
                    async context =>
                    {
                        if (Interlocked.Increment(ref _attempts) <= failures)
                        {
                            throw new InvalidOperationException(MiddlewareFailure);
                        }

                        await next(context);
                    },
                "test-outside-fault");
        }
    }

    private sealed class SettlementObserver : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly Channel<MessageDeliveryKind> _settlements = Channel.CreateUnbounded<MessageDeliveryKind>();

        public ConcurrentQueue<MessageDeliveryKind> Kinds { get; } = new();

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            Kinds.Enqueue(delivery.Kind);

            if (delivery.Kind is Acknowledged or Released or SettlementFailed or SettlementSkipped)
            {
                _settlements.Writer.TryWrite(delivery.Kind);
            }
        }

        public Task<MessageDeliveryKind> NextSettlementAsync()
        {
            return _settlements.Reader.ReadAsync(TestToken).AsTask().WaitAsync(s_timeout, TestToken);
        }
    }
}
