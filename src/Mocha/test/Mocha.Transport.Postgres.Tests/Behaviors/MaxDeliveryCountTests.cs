using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Mocha.Events;
using Mocha.Transport.Postgres.Middlewares;
using Mocha.Transport.Postgres.Tests.Helpers;
using Npgsql;
using static Mocha.MessageDeliveryKind;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public sealed class MaxDeliveryCountTests(PostgresFixture fixture)
{
    private const string QueueName = "unhandled";
    private const string ErrorQueueName = "unhandled_error";
    private const string MiddlewareFailure = "receive middleware failed";
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);
    private static readonly DateTimeOffset s_faultedAt = new(2026, 12, 18, 10, 30, 0, TimeSpan.Zero);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PublishAsync_Should_MoveMessageToErrorQueue_When_MaxDeliveryCountIsReached()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var observer = new SettlementObserver();
        var probe = new HandlerProbe();
        var middleware = new PoisonMiddleware();
        var clock = new FakeTimeProvider(s_faultedAt);
        await using var bus = await CreateBusAsync(db, observer, probe, middleware, clock: clock);
        await SetMaxDeliveryCountAsync(db, 3);
        await HoldReleasedMessagesAsync(db);

        // act
        await PublishAsync(bus, "poison");
        var settlements = new List<MessageDeliveryKind> { (await observer.NextSettlementAsync()).Kind };
        await MakeMessagesDueAsync(db);
        settlements.Add((await observer.NextSettlementAsync()).Kind);
        await MakeMessagesDueAsync(db);
        var deadLetter = await observer.NextSettlementAsync();
        settlements.Add(deadLetter.Kind);
        settlements.Add((await observer.NextSettlementAsync()).Kind);
        await MakeMessagesDueAsync(db);
        await PublishAsync(bus, "B");
        settlements.Add((await observer.NextSettlementAsync()).Kind);

        // assert
        Assert.Equal([Released, Released, DeadLettered, Acknowledged, Acknowledged], settlements);
        Assert.IsType<InvalidOperationException>(deadLetter.Exception);
        Assert.NotNull(deadLetter.MessageId);
        Assert.EndsWith("/q/" + ErrorQueueName, deadLetter.Address?.AbsolutePath);
        var message = Assert.Single(await ReadMessagesAsync(db));
        Assert.Equal(ErrorQueueName, message.Queue);
        Assert.False(message.Leased);
        Assert.Equal(0, message.DeliveryCount);
        Assert.False(message.Delivered);
        Assert.Equal(3, message.Errors.GetArrayLength());
        Assert.All(
            message.Errors.EnumerateArray(),
            e => Assert.Equal(MiddlewareFailure, e.GetProperty("message").GetString()));
        Assert.Equal(deadLetter.MessageId, message.Headers.GetProperty("messageId").GetString());
        Assert.Equal("fault", message.Headers.GetProperty("message-kind").GetString());
        Assert.Equal(
            typeof(InvalidOperationException).FullName,
            message.Headers.GetProperty("fault-exception-type").GetString());
        Assert.Equal(MiddlewareFailure, message.Headers.GetProperty("fault-message").GetString());
        Assert.Contains(nameof(PoisonMiddleware), message.Headers.GetProperty("fault-stack-trace").GetString());
        Assert.Equal(s_faultedAt, message.Headers.GetProperty("fault-timestamp").GetDateTimeOffset());
        Assert.Equal(3, middleware.PoisonAttempts);
        Assert.Equal(["B"], probe.Handled);
        var store = bus.Transport.MessageStore;
        using var batch = await store.ReadMessagesAsync(10, QueueName, Guid.NewGuid(), TestToken);
        Assert.Empty(batch.Messages);
        Assert.Equal(default, await store.GetNextWakeUpAsync(QueueName, [], TestToken));
    }

    [Fact]
    public async Task PublishAsync_Should_KeepMessageInQueue_When_MaxDeliveryCountIsReachedWithoutErrorQueue()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var observer = new SettlementObserver();
        var probe = new HandlerProbe();
        var middleware = new PoisonMiddleware();
        await using var bus = await CreateBusAsync(db, observer, probe, middleware, ErrorQueue.Disabled);
        await SetMaxDeliveryCountAsync(db, 2);
        await HoldReleasedMessagesAsync(db);

        // act
        await PublishAsync(bus, "poison");
        var settlements = new List<MessageDeliveryKind> { (await observer.NextSettlementAsync()).Kind };
        await MakeMessagesDueAsync(db);
        var limit = await observer.NextSettlementAsync();
        settlements.Add(limit.Kind);
        await MakeMessagesDueAsync(db);
        await PublishAsync(bus, "B");
        settlements.Add((await observer.NextSettlementAsync()).Kind);

        // assert
        Assert.Equal([Released, DeliveryLimitReached, Acknowledged], settlements);
        var message = Assert.Single(await ReadMessagesAsync(db));
        Assert.Equal(QueueName, message.Queue);
        Assert.False(message.Leased);
        Assert.Equal(2, message.DeliveryCount);
        Assert.Equal(2, message.Errors.GetArrayLength());
        Assert.False(message.Headers.TryGetProperty("fault-message", out _));
        Assert.Equal(2, middleware.PoisonAttempts);
        Assert.Equal(["B"], probe.Handled);
        Assert.Equal(
            (
                MiddlewareFailure,
                message.Headers.GetProperty("messageId").GetString(),
                message.Headers.GetProperty("messageType").GetString(),
                "{\"Id\":\"poison\"}",
                // no consumer has run
                null,
                null
            ),
            (
                limit.Exception?.Message,
                limit.MessageId,
                limit.MessageType,
                limit.Body,
                limit.Handler,
                limit.Attempt
            ));
        var store = bus.Transport.MessageStore;
        using var batch = await store.ReadMessagesAsync(10, QueueName, Guid.NewGuid(), TestToken);
        Assert.Empty(batch.Messages);
        Assert.Equal(default, await store.GetNextWakeUpAsync(QueueName, [], TestToken));
    }

    [Fact]
    public async Task PublishAsync_Should_DeliverMovedMessageToErrorQueueConsumer_When_MaxDeliveryCountIsReached()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var observer = new SettlementObserver();
        var probe = new HandlerProbe();
        var middleware = new PoisonMiddleware();
        await using var bus = await CreateBusAsync(db, observer, probe, middleware, ErrorQueue.Consumed);
        await SetMaxDeliveryCountAsync(db, 1);

        // act
        await PublishAsync(bus, "poison");
        var first = await observer.NextSettlementAsync();
        var second = await observer.NextSettlementAsync();
        var third = await observer.NextSettlementAsync();

        // assert
        Assert.Equal(
            [Acknowledged, Acknowledged, DeadLettered],
            new[] { first.Kind, second.Kind, third.Kind }.Order());
        var failed = Assert.Single(probe.Failed);
        Assert.Equal("poison", failed.Id);
        Assert.Equal("fault", failed.Headers["message-kind"]);
        Assert.Equal(typeof(InvalidOperationException).FullName, failed.Headers["fault-exception-type"]);
        Assert.Equal(MiddlewareFailure, failed.Headers["fault-message"]);
        Assert.True(failed.Headers.ContainsKey("fault-stack-trace"));
        Assert.True(failed.Headers.ContainsKey("fault-timestamp"));
        Assert.Equal(1, middleware.PoisonAttempts);
        Assert.Empty(probe.Handled);
        Assert.Empty(await ReadMessagesAsync(db));
    }

    [Fact]
    public async Task Receive_Should_MoveUnleasedMessageToErrorQueue_When_MaxDeliveryCountWasReachedEarlier()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var observer = new SettlementObserver();
        var probe = new HandlerProbe();
        var middleware = new PoisonMiddleware();
        await using var bus = await CreateBusAsync(db, observer, probe, middleware);

        // act
        await ExecuteAsync(
            db,
            $$"""
            INSERT INTO mocha_message (body, headers, queue_id, delivery_count, last_delivered, error_reason)
            SELECT
                '\x7b7d',
                '{"messageId":"m-1"}',
                id,
                10,
                now() - INTERVAL '1 hour',
                '[{"type":"TimeoutException","message":"earlier failure","stackTrace":null}]'
            FROM mocha_queue
            WHERE name = '{{QueueName}}';
            SELECT pg_notify('mocha_queue_changed', '{{QueueName}}');
            """);
        var deadLetter = await observer.NextSettlementAsync();
        var source = await observer.NextSettlementAsync();
        await PublishAsync(bus, "B");
        var acknowledged = await observer.NextSettlementAsync();

        // assert
        Assert.Equal(
            [DeadLettered, Acknowledged, Acknowledged],
            [deadLetter.Kind, source.Kind, acknowledged.Kind]);
        Assert.EndsWith("/q/" + ErrorQueueName, deadLetter.Address?.AbsolutePath);
        var message = Assert.Single(await ReadMessagesAsync(db));
        Assert.Equal(ErrorQueueName, message.Queue);
        Assert.False(message.Leased);
        Assert.Equal(0, message.DeliveryCount);
        Assert.False(message.Delivered);
        Assert.Equal(1, message.Errors.GetArrayLength());
        Assert.Equal("m-1", message.Headers.GetProperty("messageId").GetString());
        Assert.Equal("fault", message.Headers.GetProperty("message-kind").GetString());
        Assert.Equal("TimeoutException", message.Headers.GetProperty("fault-exception-type").GetString());
        Assert.Equal("earlier failure", message.Headers.GetProperty("fault-message").GetString());
        Assert.False(message.Headers.TryGetProperty("fault-stack-trace", out _));
        Assert.Equal(0, middleware.PoisonAttempts);
        Assert.Equal(["B"], probe.Handled);
    }

    [Fact]
    public async Task Receive_Should_ReportTheFailedHandlerAndAttempt_When_TheExceptionLeavesThePipeline()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var observer = new SettlementObserver();
        await using var bus = await CreateFailingHandlerBusAsync<FailingHandler>(
            db,
            observer,
            ErrorQueue.Default,
            static b => b.AddEventHandler<FailingHandler>());
        await SetMaxDeliveryCountAsync(db, 2);
        await HoldReleasedMessagesAsync(db);

        // act
        await PublishAsync(bus, "A");
        var released = await observer.NextSettlementAsync();
        await MakeMessagesDueAsync(db);
        var deadLetter = await observer.NextSettlementAsync();
        var source = await observer.NextSettlementAsync();

        // assert
        var handler = typeof(FailingHandler);
        Assert.Equal(
            [(Released, handler, 2), (DeadLettered, handler, 2), (Acknowledged, handler, 2)],
            new[] { released, deadLetter, source }.Select(s => (s.Kind, s.Handler, s.Attempt)));
    }

    [Fact]
    public async Task Receive_Should_ReportTheFailedHandler_When_TheMessageStaysAtTheDeliveryLimit()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var observer = new SettlementObserver();
        await using var bus = await CreateFailingHandlerBusAsync<FailingHandler>(
            db,
            observer,
            ErrorQueue.Disabled,
            static b => b.AddEventHandler<FailingHandler>());
        await SetMaxDeliveryCountAsync(db, 1);

        // act
        await PublishAsync(bus, "A");
        var limit = await observer.NextSettlementAsync();

        // assert
        Assert.Equal(
            (DeliveryLimitReached, typeof(FailingHandler), 2),
            (limit.Kind, limit.Handler, limit.Attempt));
    }

    [Fact]
    public async Task Receive_Should_ReportTheBatchHandlerAndAttempt_When_ABatchFailsAtTheLimit()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var observer = new SettlementObserver();
        await using var bus = await CreateFailingHandlerBusAsync<FailingBatchHandler>(
            db,
            observer,
            ErrorQueue.Disabled,
            static b => b.AddBatchHandler<FailingBatchHandler>(o => o.MaxBatchSize = 1));
        await SetMaxDeliveryCountAsync(db, 1);

        // act
        await PublishAsync(bus, "A");
        var limit = await observer.NextSettlementAsync();

        // assert
        Assert.Equal(
            (DeliveryLimitReached, typeof(FailingBatchHandler), 2),
            (limit.Kind, limit.Handler, limit.Attempt));
    }

    [Fact]
    public async Task Receive_Should_ReportTheContentAndErrorOfTheRow_When_TheSweepMovesIt()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var observer = new SettlementObserver();
        var middleware = new PoisonMiddleware();
        var clock = new FakeTimeProvider(s_faultedAt);
        await using var bus = await CreateBusAsync(
            db,
            observer,
            new HandlerProbe(),
            middleware,
            clock: clock);

        // act
        await ExecuteAsync(
            db,
            $$"""
            INSERT INTO mocha_message (body, headers, queue_id, delivery_count, last_delivered, error_reason)
            SELECT
                '\x7b7d',
                '{"messageId":"m-1","correlationId":"c-1","messageType":"urn:message:test","origin":"a"}',
                id,
                10,
                now() - INTERVAL '1 hour',
                '[{"type":"IOException","message":"first failure","stackTrace":null},
                  {"type":"TimeoutException","message":"last failure","stackTrace":null}]'
            FROM mocha_queue
            WHERE name = '{{QueueName}}';
            SELECT pg_notify('mocha_queue_changed', '{{QueueName}}');
            """);
        var deadLetter = await observer.NextSettlementAsync();

        // assert
        var exception = Assert.IsType<RemoteErrorException>(deadLetter.Exception);
        Assert.Equal(
            ("TimeoutException", "last failure", "m-1", "c-1"),
            (exception.ErrorCode, exception.ErrorMessage, exception.MessageId, exception.CorrelationId));
        Assert.Equal(
            ("{}", "urn:message:test", null, null),
            (deadLetter.Body, deadLetter.MessageType, deadLetter.Handler, deadLetter.Attempt));
        // the headers of the row before the move added the fault headers
        Assert.Equal(["origin"], deadLetter.HeaderKeys);
        var moved = (await ReadMessagesAsync(db))[0];
        Assert.Equal(s_faultedAt, moved.Headers.GetProperty("fault-timestamp").GetDateTimeOffset());
    }

    [Fact]
    public async Task ReadMessagesAsync_Should_ReturnNothing_When_MaxDeliveryCountIsReached()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await Store.CreateAsync(db, QueueName);
        await store.Messages.SendAsync("{}"u8.ToArray(), null, QueueName, null, TestToken);
        await ExecuteAsync(
            db,
            "UPDATE mocha_message SET delivery_count = max_delivery_count, last_delivered = now() - INTERVAL '1 hour'");

        // act
        using var batch = await store.Messages.ReadMessagesAsync(10, QueueName, Guid.NewGuid(), TestToken);
        var next = await store.Messages.GetNextWakeUpAsync(QueueName, [], TestToken);

        // assert
        Assert.Empty(batch.Messages);
        Assert.Equal(default, next);
    }

    [Fact]
    public async Task MoveToErrorQueueAsync_Should_MoveLeasedMessage_When_ErrorQueueExists()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await Store.CreateAsync(db, QueueName, ErrorQueueName);
        var consumerId = Guid.NewGuid();
        await store.Messages.SendAsync(
            "{}"u8.ToArray(),
            """{"messageId":"m-1"}"""u8.ToArray(),
            QueueName,
            DateTimeOffset.UtcNow.AddMinutes(-1),
            TestToken);
        using var batch = await store.Messages.ReadMessagesAsync(10, QueueName, consumerId, TestToken);
        var id = batch.Messages[0].TransportMessageId;
        await store.Messages.UpdateErrorReasonAsync(id, new ErrorInfo("First", "first failure", null), TestToken);

        // act
        var moved = await store.Messages.MoveToErrorQueueAsync(
            id,
            consumerId,
            ErrorQueueName,
            new ErrorInfo("Second", "second failure", "at Test"),
            "Tests.Second",
            s_faultedAt,
            TestToken);

        // assert
        Assert.True(moved);
        var message = Assert.Single(await ReadMessagesAsync(db));
        Assert.Equal(id, message.Id);
        Assert.Equal(ErrorQueueName, message.Queue);
        Assert.False(message.Leased);
        Assert.Equal(0, message.DeliveryCount);
        Assert.False(message.Delivered);
        Assert.False(message.Scheduled);
        Assert.Equal(
            ["first failure", "second failure"],
            message.Errors.EnumerateArray().Select(e => e.GetProperty("message").GetString()));
        Assert.Equal("m-1", message.Headers.GetProperty("messageId").GetString());
        Assert.Equal("fault", message.Headers.GetProperty("message-kind").GetString());
        Assert.Equal("Tests.Second", message.Headers.GetProperty("fault-exception-type").GetString());
        Assert.Equal("Second", message.Errors[1].GetProperty("type").GetString());
        Assert.Equal("second failure", message.Headers.GetProperty("fault-message").GetString());
        Assert.Equal("at Test", message.Headers.GetProperty("fault-stack-trace").GetString());
        Assert.Equal(s_faultedAt, message.Headers.GetProperty("fault-timestamp").GetDateTimeOffset());
    }

    [Fact]
    public async Task MoveToErrorQueueAsync_Should_LeaveMessage_When_ErrorQueueDoesNotExist()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await Store.CreateAsync(db, QueueName);
        var consumerId = Guid.NewGuid();
        await store.Messages.SendAsync("{}"u8.ToArray(), null, QueueName, null, TestToken);
        using var batch = await store.Messages.ReadMessagesAsync(10, QueueName, consumerId, TestToken);

        // act
        var moved = await store.Messages.MoveToErrorQueueAsync(
            batch.Messages[0].TransportMessageId,
            consumerId,
            ErrorQueueName,
            new ErrorInfo("Second", "second failure", null),
            "Tests.Second",
            s_faultedAt,
            TestToken);

        // assert
        Assert.False(moved);
        var message = Assert.Single(await ReadMessagesAsync(db));
        Assert.Equal(QueueName, message.Queue);
        Assert.True(message.Leased);
        Assert.Equal(1, message.DeliveryCount);
        Assert.Equal(0, message.Errors.GetArrayLength());
        Assert.Equal(JsonValueKind.Null, message.Headers.ValueKind);
    }

    [Fact]
    public async Task MoveToErrorQueueAsync_Should_LeaveMessage_When_LeaseBelongsToAnotherConsumer()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await Store.CreateAsync(db, QueueName, ErrorQueueName);
        await store.Messages.SendAsync("{}"u8.ToArray(), null, QueueName, null, TestToken);
        using var batch = await store.Messages.ReadMessagesAsync(10, QueueName, Guid.NewGuid(), TestToken);

        // act
        var moved = await store.Messages.MoveToErrorQueueAsync(
            batch.Messages[0].TransportMessageId,
            Guid.NewGuid(),
            ErrorQueueName,
            new ErrorInfo("Second", "second failure", null),
            "Tests.Second",
            s_faultedAt,
            TestToken);

        // assert
        Assert.False(moved);
        var message = Assert.Single(await ReadMessagesAsync(db));
        Assert.Equal(QueueName, message.Queue);
        Assert.True(message.Leased);
        Assert.Equal(0, message.Errors.GetArrayLength());
    }

    [Fact]
    public async Task MoveToErrorQueueAsync_Should_LeaveMessage_When_ErrorQueueIsTheSourceQueue()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await Store.CreateAsync(db, QueueName);
        var consumerId = Guid.NewGuid();
        await store.Messages.SendAsync("{}"u8.ToArray(), null, QueueName, null, TestToken);
        using var batch = await store.Messages.ReadMessagesAsync(10, QueueName, consumerId, TestToken);

        // act
        var moved = await store.Messages.MoveToErrorQueueAsync(
            batch.Messages[0].TransportMessageId,
            consumerId,
            QueueName,
            new ErrorInfo("Second", "second failure", null),
            "Tests.Second",
            s_faultedAt,
            TestToken);

        // assert
        Assert.False(moved);
        var message = Assert.Single(await ReadMessagesAsync(db));
        Assert.True(message.Leased);
        Assert.Equal(1, message.DeliveryCount);
    }

    [Fact]
    public async Task MoveExhaustedMessagesAsync_Should_MoveOnlyUnleasedMessagesOfQueue_When_MaxDeliveryCountIsReached()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await Store.CreateAsync(db, QueueName, ErrorQueueName, "other");
        await ExecuteAsync(
            db,
            $$"""
            INSERT INTO mocha_message (body, headers, queue_id, delivery_count, consumer_id, last_delivered)
            SELECT '\x7b7d', jsonb_build_object('messageId', v.id), q.id, v.delivery_count, v.consumer_id, now()
            FROM (VALUES
                ('exhausted', '{{QueueName}}', 10, NULL::uuid),
                ('leased', '{{QueueName}}', 10, gen_random_uuid()),
                ('retrying', '{{QueueName}}', 9, NULL::uuid),
                ('elsewhere', 'other', 10, NULL::uuid)) AS v(id, queue, delivery_count, consumer_id)
            JOIN mocha_queue q ON q.name = v.queue
            """);

        // act
        var moved = await store.Messages.MoveExhaustedMessagesAsync(
            10,
            QueueName,
            ErrorQueueName,
            s_faultedAt,
            [],
            TestToken);

        // assert
        var messages = await ReadMessagesAsync(db);
        var exhausted = messages.Single(m => m.Headers.GetProperty("messageId").GetString() == "exhausted");
        Assert.Equal(
            [(exhausted.Id, "exhausted")],
            moved.Select(m => (m.Item.TransportMessageId, m.MessageId)));
        (string, string, int)[] expected =
        [
            ("elsewhere", "other", 10),
            ("exhausted", ErrorQueueName, 0),
            ("leased", QueueName, 10),
            ("retrying", QueueName, 9)
        ];
        Assert.Equal(
            expected,
            messages
                .Select(m => (m.Headers.GetProperty("messageId").GetString()!, m.Queue, m.DeliveryCount))
                .Order());
        Assert.False(exhausted.Delivered);
        Assert.Equal(0, exhausted.Errors.GetArrayLength());
        Assert.Equal("fault", exhausted.Headers.GetProperty("message-kind").GetString());
        Assert.Equal(s_faultedAt, exhausted.Headers.GetProperty("fault-timestamp").GetDateTimeOffset());
        Assert.False(exhausted.Headers.TryGetProperty("fault-message", out _));
    }

    [Fact]
    public async Task MoveExhaustedMessagesAsync_Should_MoveAtMostCount_When_MoreMessagesAreExhausted()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var store = await Store.CreateAsync(db, QueueName, ErrorQueueName);
        await ExecuteAsync(
            db,
            $"""
            INSERT INTO mocha_message (body, queue_id, delivery_count)
            SELECT '\x7b7d', q.id, 10
            FROM mocha_queue q, generate_series(1, 3)
            WHERE q.name = '{QueueName}'
            """);

        // act
        var moved = await store.Messages.MoveExhaustedMessagesAsync(
            2,
            QueueName,
            ErrorQueueName,
            s_faultedAt,
            [],
            TestToken);

        // assert
        Assert.Equal(2, moved.Count);
        var messages = await ReadMessagesAsync(db);
        Assert.Equal(2, messages.Count(m => m.Queue == ErrorQueueName));
        Assert.Equal(1, messages.Count(m => m.Queue == QueueName));
    }

    private Task<DatabaseContext> CreateDatabaseAsync()
        => fixture.CreateDatabaseAsync($"max_{Guid.NewGuid():N}");

    private static Task<TestBus> CreateBusAsync(
        DatabaseContext db,
        SettlementObserver observer,
        HandlerProbe probe,
        PoisonMiddleware middleware,
        ErrorQueue errorQueue = ErrorQueue.Default,
        TimeProvider? clock = null)
    {
        var builder = new ServiceCollection()
            .AddSingleton(probe)
            .AddSingleton(clock ?? TimeProvider.System)
            .AddMessageBus()
            .AddDiagnosticEventListener(observer)
            .AddEventHandler<RecordingHandler>();

        if (errorQueue == ErrorQueue.Consumed)
        {
            builder.AddConsumer<FailedWorkConsumer>();
        }

        return builder
            .AddPostgres(t =>
            {
                t.ConnectionString(db.ConnectionString);
                t.UseReceive(middleware.Create(), after: PostgresReceiveMiddlewares.Parsing.Key);
                var endpoint = t.Endpoint(QueueName).Handler<RecordingHandler>().MaxConcurrency(1);

                if (errorQueue == ErrorQueue.Disabled)
                {
                    endpoint.DisableFaultEndpoint();
                }

                if (errorQueue == ErrorQueue.Consumed)
                {
                    t.Queue(ErrorQueueName).Kind(ReceiveEndpointKind.Error).Consumer<FailedWorkConsumer>();
                }
            })
            .BuildTestBusAsync();
    }

    // The handler always throws, and without the fault and dead letter middlewares its exception
    // reaches the transport. The policy retries once and does not redeliver, so the last attempt
    // of a delivery is the second one.
    private static Task<TestBus> CreateFailingHandlerBusAsync<THandler>(
        DatabaseContext db,
        SettlementObserver observer,
        ErrorQueue errorQueue,
        Action<IMessageBusHostBuilder> addHandler)
        where THandler : class, IHandler
    {
        var builder = new ServiceCollection()
            .AddMessageBus()
            .AddDiagnosticEventListener(observer)
            .AddResilience(
                policy => policy
                    .On<Exception>()
                    .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant));
        addHandler(builder);

        return builder
            .AddPostgres(t =>
            {
                t.ConnectionString(db.ConnectionString);
                RemoveFaultMiddlewares(t);
                var endpoint = t.Endpoint(QueueName).Handler<THandler>().MaxConcurrency(1);

                if (errorQueue == ErrorQueue.Disabled)
                {
                    endpoint.DisableFaultEndpoint();
                }
            })
            .BuildTestBusAsync();
    }

    // Both would otherwise take the exception of a handler before it reaches the transport.
    internal static void RemoveFaultMiddlewares(IPostgresMessagingTransportDescriptor transport)
        => ((IMessagingDescriptor<PostgresTransportConfiguration>)transport)
            .Extend()
            .Configuration
            .ReceivePipelineModifiers
            .Add(
                pipeline => pipeline.RemoveAll(
                    m => m.Key == ReceiveMiddlewares.Fault.Key
                        || m.Key == ReceiveMiddlewares.DeadLetter.Key));

    private static async Task PublishAsync(TestBus bus, string id)
    {
        using var scope = bus.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await messageBus.PublishAsync(new Work(id), TestToken);
    }

    private static Task SetMaxDeliveryCountAsync(DatabaseContext db, int maxDeliveryCount)
        => ExecuteAsync(
            db,
            $"ALTER TABLE mocha_message ALTER COLUMN max_delivery_count SET DEFAULT {maxDeliveryCount}");

    private static Task MakeMessagesDueAsync(DatabaseContext db)
        => ExecuteAsync(
            db,
            $"""
            UPDATE mocha_message SET last_delivered = now() - INTERVAL '3 hours' WHERE last_delivered IS NOT NULL;
            SELECT pg_notify('mocha_queue_changed', '{QueueName}');
            """);

    private static Task HoldReleasedMessagesAsync(DatabaseContext db)
        => ExecuteAsync(
            db,
            """
            CREATE FUNCTION hold_released_message() RETURNS trigger AS $$
            BEGIN
                IF OLD.consumer_id IS NOT NULL AND NEW.consumer_id IS NULL AND OLD.queue_id = NEW.queue_id THEN
                    NEW.last_delivered := now() + INTERVAL '1 hour';
                END IF;
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER hold_released_message BEFORE UPDATE ON mocha_message
            FOR EACH ROW EXECUTE FUNCTION hold_released_message();
            """);

    private static async Task ExecuteAsync(DatabaseContext db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(TestToken);
    }

    private static async Task<List<QueuedMessage>> ReadMessagesAsync(DatabaseContext db)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                m.transport_message_id,
                q.name,
                m.consumer_id IS NOT NULL,
                m.delivery_count,
                m.last_delivered IS NOT NULL,
                m.scheduled_time IS NOT NULL,
                COALESCE(m.error_reason, '[]'::jsonb)::text,
                COALESCE(m.headers, 'null'::jsonb)::text
            FROM mocha_message m
            JOIN mocha_queue q ON q.id = m.queue_id
            """;
        await using var reader = await command.ExecuteReaderAsync(TestToken);
        var messages = new List<QueuedMessage>();
        while (await reader.ReadAsync(TestToken))
        {
            messages.Add(
                new QueuedMessage(
                    reader.GetGuid(0),
                    reader.GetString(1),
                    reader.GetBoolean(2),
                    reader.GetInt32(3),
                    reader.GetBoolean(4),
                    reader.GetBoolean(5),
                    JsonDocument.Parse(reader.GetString(6)).RootElement,
                    JsonDocument.Parse(reader.GetString(7)).RootElement));
        }

        return messages;
    }

    public sealed record Work(string Id);

    public sealed record FailedWork(string Id, Dictionary<string, object?> Headers);

    private sealed record QueuedMessage(
        Guid Id,
        string Queue,
        bool Leased,
        int DeliveryCount,
        bool Delivered,
        bool Scheduled,
        JsonElement Errors,
        JsonElement Headers);

    private sealed record Settlement(
        MessageDeliveryKind Kind,
        string? MessageId,
        string? MessageType,
        string? Body,
        string[] HeaderKeys,
        Exception? Exception,
        Uri? Address,
        Type? Handler,
        int? Attempt);

    private enum ErrorQueue
    {
        Default,
        Disabled,
        Consumed
    }

    public sealed class HandlerProbe
    {
        public ConcurrentQueue<string> Handled { get; } = new();

        public ConcurrentQueue<FailedWork> Failed { get; } = new();
    }

    public sealed class RecordingHandler(HandlerProbe probe) : IEventHandler<Work>
    {
        public ValueTask HandleAsync(Work message, CancellationToken cancellationToken)
        {
            probe.Handled.Enqueue(message.Id);
            return ValueTask.CompletedTask;
        }
    }

    public sealed class FailingHandler : IEventHandler<Work>
    {
        public ValueTask HandleAsync(Work message, CancellationToken cancellationToken)
            => throw new InvalidOperationException(MiddlewareFailure);
    }

    public sealed class FailingBatchHandler : IBatchEventHandler<Work>
    {
        public ValueTask HandleAsync(IMessageBatch<Work> batch, CancellationToken cancellationToken)
            => throw new InvalidOperationException(MiddlewareFailure);
    }

    public sealed class FailedWorkConsumer(HandlerProbe probe) : IConsumer<Work>
    {
        public ValueTask ConsumeAsync(IConsumeContext<Work> context)
        {
            var headers = new Dictionary<string, object?>();
            foreach (var header in context.Headers)
            {
                headers[header.Key] = header.Value;
            }

            probe.Failed.Enqueue(new FailedWork(context.Message.Id, headers));
            return ValueTask.CompletedTask;
        }
    }

    private sealed class PoisonMiddleware
    {
        private int _poisonAttempts;

        public int PoisonAttempts => Volatile.Read(ref _poisonAttempts);

        public ReceiveMiddlewareConfiguration Create()
        {
            return new ReceiveMiddlewareConfiguration(
                (factoryContext, next) =>
                    factoryContext.Endpoint.Name != QueueName
                        ? next
                        : async context =>
                        {
                            if (context.Envelope is { } envelope && envelope.Body.Span.IndexOf("poison"u8) >= 0)
                            {
                                Interlocked.Increment(ref _poisonAttempts);
                                throw new InvalidOperationException(MiddlewareFailure);
                            }

                            await next(context);
                        },
                "test-outside-fault");
        }
    }

    private sealed class SettlementObserver : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly Channel<Settlement> _settlements = Channel.CreateUnbounded<Settlement>();

        public ConcurrentQueue<MessageDeliveryKind> Kinds { get; } = new();

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            Kinds.Enqueue(delivery.Kind);

            if (delivery.Kind is Acknowledged or Released or DeadLettered or SettlementFailed or SettlementSkipped
                or DeliveryLimitReached)
            {
                // The buffers of the envelope are reused after the report.
                var envelope = delivery.Envelope;
                _settlements.Writer.TryWrite(
                    new Settlement(
                        delivery.Kind,
                        envelope?.MessageId,
                        envelope?.MessageType,
                        envelope is null ? null : Encoding.UTF8.GetString(envelope.Body.Span),
                        envelope?.Headers?.Select(h => h.Key).ToArray() ?? [],
                        delivery.Exception,
                        delivery.Address,
                        delivery.Consumer?.Identity,
                        delivery.Attempt));
            }
        }

        public Task<Settlement> NextSettlementAsync()
            => _settlements.Reader.ReadAsync(TestToken).AsTask().WaitAsync(s_timeout, TestToken);
    }

    private sealed class Store(PostgresConnectionManager connectionManager, PostgresSchemaOptions schemaOptions)
        : IAsyncDisposable
    {
        public PostgresMessageStore Messages { get; } =
            new(connectionManager, schemaOptions, TimeProvider.System);

        public static async Task<Store> CreateAsync(DatabaseContext db, params string[] queues)
        {
            var schemaOptions = new PostgresSchemaOptions();
            var connectionManager = new PostgresConnectionManager(
                db.ConnectionString,
                schemaOptions,
                NullLogger<PostgresConnectionManager>.Instance);
            await connectionManager.EnsureMigratedAsync(TestToken);

            foreach (var queue in queues)
            {
                await ExecuteAsync(db, $"INSERT INTO mocha_queue (name) VALUES ('{queue}')");
            }

            return new Store(connectionManager, schemaOptions);
        }

        public ValueTask DisposeAsync() => connectionManager.DisposeAsync();
    }
}
