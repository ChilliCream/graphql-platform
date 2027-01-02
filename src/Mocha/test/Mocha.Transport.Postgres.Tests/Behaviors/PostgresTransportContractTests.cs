using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Mocha.Middlewares;
using Mocha.Transport.Postgres.Middlewares;
using Mocha.Transport.Postgres.Tasks;
using Mocha.Transport.Postgres.Tests.Helpers;
using Npgsql;
using static Mocha.MessageDeliveryKind;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public sealed class PostgresTransportContractTests(PostgresFixture fixture) : TransportContractTests
{
    private const string Queue = $"/q/{OrdersQueue}";
    private const string ErrorQueue = $"/q/{OrdersErrorQueue}";
    private const string Poison = "poison";
    // The report has no queue address.
    private const string Unmatched = "NoConsumerMatched ";
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);

    protected override async Task<ContractBus> CreateBusAsync(
        ContractTopology topology,
        Action<IMessageBusHostBuilder> configure)
    {
        var db = await CreateDatabaseAsync();
        return CreateBus(db, configure, t => Configure(t, topology), db.DisposeAsync);
    }

    [Fact]
    public async Task Receive_Should_ReportReleasedThenAcknowledged_When_ReceivePipelineThrowsOnce()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var middleware = new PoisonMiddleware(failures: 1);
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Default);

        // act
        await PublishAsync(bus, Poison);
        await recorder.WaitAsync(Released, Queue, 1, TestToken);
        await MakeMessagesDueAsync(db);
        await recorder.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        var released = recorder.Of(Released).Single();
        Assert.Equal(
            [$"Acknowledged {Queue}", $"Enqueued {Queue}", $"Released {Queue}"],
            QueueFacts(recorder, messageId));
        Assert.IsType<InvalidOperationException>(released.Exception);
        Assert.False(released.HasContext);
        Assert.True(released.Sequence < recorder.Of(Acknowledged).Single().Sequence);
    }

    [Fact]
    public async Task Receive_Should_ReportMoveThenAcknowledgeSource_When_MaxDeliveryCountIsReached()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var middleware = new PoisonMiddleware();
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Default);
        await SetMaxDeliveryCountAsync(db, 1);

        // act
        await PublishAsync(bus, Poison);
        await recorder.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        var moved = recorder.Of(DeadLettered).Single();
        Assert.Equal(
            [
                $"Acknowledged {Queue}",
                $"DeadLettered {ErrorQueue}",
                $"Enqueued {Queue}",
                $"Enqueued {ErrorQueue}"
            ],
            QueueFacts(recorder, messageId));
        Assert.IsType<InvalidOperationException>(moved.Exception);
        Assert.True(moved.Sequence < recorder.Of(Acknowledged).Single().Sequence);
        Assert.Equal([(OrdersErrorQueue, 0)], await ReadQueuedAsync(db));
    }

    [Fact]
    public async Task Receive_Should_ReportEnqueuedAtErrorQueue_When_MovedMessageIsConsumedThere()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var middleware = new PoisonMiddleware();
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Consumed);
        await SetMaxDeliveryCountAsync(db, 1);

        // act
        await PublishAsync(bus, Poison);
        await recorder.WaitAsync(Acknowledged, ErrorQueue, 1, TestToken);
        await recorder.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        var facts = recorder.Facts
            .Where(f => f.MessageId == messageId && f.Address is not null)
            .Select(f => $"{f.Kind} {f.Queue}")
            .ToArray();
        var moved = facts.Where(f => f != $"Enqueued {Queue}" && f != $"Acknowledged {ErrorQueue}");
        Assert.Equal(
            [$"Enqueued {ErrorQueue}", $"DeadLettered {ErrorQueue}", $"Acknowledged {Queue}"],
            moved);
        Assert.Single(facts, f => f == $"Enqueued {Queue}");
        Assert.Single(facts, f => f == $"Acknowledged {ErrorQueue}");
    }

    [Fact]
    public async Task Receive_Should_ReportMoveWithMessageId_When_SweepMovesAnExhaustedMessage()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var middleware = new PoisonMiddleware();
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Default);

        // act
        await InsertExhaustedMessageAsync(db, "swept");
        await recorder.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        var facts = recorder.Facts.Where(f => f.MessageId == "swept").ToArray();
        Assert.Equal(
            [$"Enqueued {ErrorQueue}", $"DeadLettered {ErrorQueue}", $"Acknowledged {Queue}"],
            facts.Select(f => $"{f.Kind} {f.Queue}"));
        Assert.All(facts, f => Assert.Null(f.Exception));
        Assert.Equal([(OrdersErrorQueue, 0)], await ReadQueuedAsync(db));
    }

    [Fact]
    public async Task Receive_Should_ReportEnqueued_When_TheSweptRowHasNoMessageId()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var middleware = new PoisonMiddleware();
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Default);

        // act
        var rows = await InsertExhaustedRowsAsync(db, ("{}", null));
        await recorder.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        Assert.Equal(
            [$"Enqueued {ErrorQueue}", $"DeadLettered {ErrorQueue}", $"Acknowledged {Queue}"],
            RowFacts(recorder, rows[0]));
    }

    [Fact]
    public async Task Receive_Should_ReportEveryRowOfTheSweep_When_ARowCannotBeRead()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var middleware = new PoisonMiddleware();
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Default);
        const string error = """[{"type":"TimeoutException","message":"earlier failure"}]""";

        // act
        var rows = await InsertExhaustedRowsAsync(
            db,
            (UnreadableHeaders(""), null),
            (UnreadableHeaders("\"messageId\":\"unreadable\","), error),
            ("""{"messageId":"bad-error"}""", "[1]"),
            ("""{"messageId":"readable"}""", error));
        await recorder.WaitAsync(Acknowledged, Queue, 4, TestToken);

        // assert
        string[] moved =
            [$"Enqueued {ErrorQueue}", $"DeadLettered {ErrorQueue}", $"Acknowledged {Queue}"];
        Assert.All(rows, row => Assert.Equal(moved, RowFacts(recorder, row)));
        Assert.Equal(
            [
                (null, null),
                ("unreadable", "RemoteErrorException"),
                ("bad-error", null),
                ("readable", "RemoteErrorException")
            ],
            rows.Select(
                row => recorder.Facts
                    .Where(f => f.DeliveryId == row && f.Kind == DeadLettered)
                    .Select(f => (f.MessageId, f.Exception?.GetType().Name))
                    .Single()));
    }

    [Fact]
    public async Task Receive_Should_ReportEnqueuedAtErrorQueue_When_SweepMovesToAConsumedErrorQueue()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var middleware = new PoisonMiddleware();
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Consumed);

        // act
        await InsertExhaustedMessageAsync(db, "swept");
        await recorder.WaitAsync(Acknowledged, ErrorQueue, 1, TestToken);
        await recorder.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        var facts = recorder.Facts
            .Where(f => f.MessageId == "swept")
            .Select(f => $"{f.Kind} {f.Queue}")
            .ToArray();
        Assert.Equal(
            [$"Enqueued {ErrorQueue}", $"DeadLettered {ErrorQueue}", $"Acknowledged {Queue}"],
            facts.Where(f => f != Unmatched && f != $"Acknowledged {ErrorQueue}"));
        Assert.Single(facts, f => f == Unmatched);
        Assert.Single(facts, f => f == $"Acknowledged {ErrorQueue}");
    }

    [Fact]
    public async Task Receive_Should_ReportEveryMoveFact_When_ErrorQueueAcknowledgesBeforeTheSweepReports()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var gate = new ErrorQueueGate(recorder, TestToken);
        var middleware = new PoisonMiddleware();
        await using var bus = await StartAsync(db, gate, middleware, ErrorQueueMode.Consumed);

        // act
        await InsertExhaustedMessageAsync(db, "swept");
        await recorder.WaitAsync(Acknowledged, ErrorQueue, 1, TestToken);
        var held = SweptFacts(recorder);
        gate.Release();
        await recorder.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        Assert.Equal([Unmatched, $"Acknowledged {ErrorQueue}"], held);
        Assert.Equal(
            [
                Unmatched,
                $"Acknowledged {ErrorQueue}",
                $"Enqueued {ErrorQueue}",
                $"DeadLettered {ErrorQueue}",
                $"Acknowledged {Queue}"
            ],
            SweptFacts(recorder));
    }

    [Fact]
    public async Task Receive_Should_ReportDeliveryLimitReached_When_MessageIsKeptAfterMaxDeliveryCount()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var middleware = new PoisonMiddleware();
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Disabled);
        await SetMaxDeliveryCountAsync(db, 1);

        // act
        await PublishAsync(bus, Poison);
        await recorder.WaitAsync(DeliveryLimitReached, Queue, 1, TestToken);
        await MakeMessagesDueAsync(db);
        await PublishAsync(bus, "handled");
        await recorder.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        var poisonId = recorder.Of(TransportSending)[0].MessageId!;
        var handledId = recorder.Of(TransportSending)[1].MessageId!;
        Assert.Equal(
            [$"DeliveryLimitReached {Queue}", $"Enqueued {Queue}"],
            QueueFacts(recorder, poisonId));
        Assert.Equal([$"Acknowledged {Queue}", $"Enqueued {Queue}"], QueueFacts(recorder, handledId));
        Assert.IsType<InvalidOperationException>(recorder.Of(DeliveryLimitReached).Single().Exception);
        Assert.Equal([(OrdersQueue, 1)], await ReadQueuedAsync(db));
    }

    [Fact]
    public async Task Receive_Should_ReportSettlementFailedThenReleased_When_DeleteFails()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var middleware = new PoisonMiddleware(failures: 0);
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Default);
        await ExecuteAsync(
            db,
            """
            CREATE FUNCTION reject_delete() RETURNS trigger AS $$
            BEGIN
                RAISE EXCEPTION 'delete rejected';
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER reject_delete BEFORE DELETE ON mocha_message
            FOR EACH ROW EXECUTE FUNCTION reject_delete();
            """);

        // act
        await PublishAsync(bus, "handled");
        await recorder.WaitAsync(Released, Queue, 1, TestToken);
        await ExecuteAsync(db, "DROP TRIGGER reject_delete ON mocha_message");
        await MakeMessagesDueAsync(db);
        await recorder.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        var settlement = recorder.Facts
            .Where(f => f.MessageId == messageId && f.Address is not null && f.Kind is not Enqueued)
            .Select(f => $"{f.Kind} {f.Queue}");
        var failed = recorder.Of(SettlementFailed).Single();
        Assert.Equal(
            [$"SettlementFailed {Queue}", $"Released {Queue}", $"Acknowledged {Queue}"],
            settlement);
        Assert.IsType<PostgresException>(failed.Exception);
        Assert.Same(failed.Exception, recorder.Of(Released).Single().Exception);
        var copy = Assert.Single(recorder.Of(Enqueued));
        Assert.Equal(
            [(copy.DeliveryId, Broker(db))],
            CopyReports(recorder).Select(f => (f.DeliveryId, f.Broker)).Distinct());
    }

    [Fact]
    public async Task Receive_Should_ReportNoAcknowledged_When_TheRowWasDeletedByAnother()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var gate = new LeaseGate();
        var middleware = new PoisonMiddleware(gate: gate);
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Default);
        await PublishAsync(bus, "held");
        await gate.Entered.Task.WaitAsync(s_timeout, TestToken);
        await ExecuteAsync(db, "DELETE FROM mocha_message");

        // act
        await SettleTheHeldMessageAsync(bus, recorder, gate);

        // assert
        var messageId = recorder.Of(TransportSending)[0].MessageId!;
        Assert.Equal([$"Enqueued {Queue}"], QueueFacts(recorder, messageId));
    }

    // With a limit of one delivery the held message fails at its limit.
    [Theory]
    [InlineData(10, true)]
    [InlineData(1, true)]
    [InlineData(1, false)]
    public async Task Receive_Should_LeaveTheLeaseOfAnother_When_AMessageFailsThatAnotherConsumerTook(
        int maxDeliveryCount,
        bool hasErrorQueue)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var gate = new LeaseGate();
        var middleware = new PoisonMiddleware(gate: gate);
        var errorQueue = hasErrorQueue ? ErrorQueueMode.Default : ErrorQueueMode.Disabled;
        await using var bus = await StartAsync(db, recorder, middleware, errorQueue);
        await SetMaxDeliveryCountAsync(db, maxDeliveryCount);
        await PublishAsync(bus, "held poison");
        await gate.Entered.Task.WaitAsync(s_timeout, TestToken);
        var other = await GiveLeaseToAnotherConsumerAsync(db);

        // act
        await SettleTheHeldMessageAsync(bus, recorder, gate);

        // assert
        var messageId = recorder.Of(TransportSending)[0].MessageId!;
        Assert.Equal([$"Enqueued {Queue}"], QueueFacts(recorder, messageId));
        Assert.Equal([other], await ReadLeasesAsync(db));
    }

    [Fact]
    public async Task Receive_Should_DeleteAndAcknowledge_When_AnotherConsumerTookTheLease()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var gate = new LeaseGate();
        var middleware = new PoisonMiddleware(gate: gate);
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Default);
        await PublishAsync(bus, "held");
        await gate.Entered.Task.WaitAsync(s_timeout, TestToken);
        await GiveLeaseToAnotherConsumerAsync(db);

        // act
        await SettleTheHeldMessageAsync(bus, recorder, gate);

        // assert
        var messageId = recorder.Of(TransportSending)[0].MessageId!;
        Assert.Equal(
            [$"Acknowledged {Queue}", $"Enqueued {Queue}"],
            QueueFacts(recorder, messageId));
        Assert.Empty(await ReadLeasesAsync(db));
    }

    [Fact]
    public async Task StopAsync_Should_ReportNoSettlement_When_HandlerIsInterrupted()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var gate = new HandlerGate();
        await using var bus = CreateBus(
            db,
            b =>
            {
                b.Services.AddSingleton(gate);
                b.AddDiagnosticEventListener(recorder).AddEventHandler<BlockingOrderHandler>();
            },
            t => t.Endpoint(OrdersQueue).Handler<BlockingOrderHandler>(),
            static () => default);
        await bus.Runtime.StartAsync(TestToken);
        await PublishAsync(bus, "blocked");
        await gate.Entered.Task.WaitAsync(s_timeout, TestToken);

        // act
        await bus.Runtime.StopAsync(TestToken);

        // assert
        var messageId = recorder.Of(TransportSending).Single().MessageId!;
        Assert.Equal([$"Enqueued {Queue}"], QueueFacts(recorder, messageId));
        Assert.Single(recorder.Of(ReceiverStopped), f => f.Queue == Queue);
        Assert.Equal([(OrdersQueue, 0)], await ReadQueuedAsync(db));
    }

    [Fact]
    public async Task PublishAsync_Should_ReportTheSameQueueAddressOnBothHosts_When_HostsShareTheDatabase()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var consumerFacts = new DeliveryRecorder();
        var publisherFacts = new DeliveryRecorder();
        await using var consumer = await StartAsync(
            db,
            consumerFacts,
            new PoisonMiddleware(failures: 0),
            ErrorQueueMode.Default);
        await using var publisher = CreateBus(
            db,
            b => b.AddDiagnosticEventListener(publisherFacts),
            static _ => { },
            static () => default);
        await publisher.Runtime.StartAsync(TestToken);

        // act
        await PublishAsync(publisher, "shared");
        await consumerFacts.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        var enqueued = publisherFacts.Of(Enqueued).Single();
        var acknowledged = consumerFacts.Of(Acknowledged).Single();
        Assert.Equal(enqueued.Address, acknowledged.Address);
        Assert.Equal(enqueued.MessageId, acknowledged.MessageId);
        Assert.Contains(consumerFacts.Of(ReceiverStarted), f => f.Address == enqueued.Address);
        Assert.Empty(consumerFacts.Of(Enqueued));
        Assert.Empty(publisherFacts.Of(Acknowledged));
    }

    [Fact]
    public async Task ScheduleSendAsync_Should_ReportEnqueuedWithToken_When_ScheduledTimeIsDue()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        await using var bus = await StartScheduledAsync(db, recorder);
        var due = TimeProvider.System.GetUtcNow().AddMinutes(-1);
        var message = new ProcessPayment { OrderId = "scheduled", Amount = 1 };
        string? token = null;

        // act
        await bus.DispatchAsync(
            async b => token = (await b.ScheduleSendAsync(message, due, TestToken)).Token);
        await recorder.WaitAsync(Acknowledged, 1, TestToken);

        // assert
        var enqueued = recorder.Of(Enqueued).Single();
        var acknowledged = recorder.Of(Acknowledged).Single();
        Assert.Equal((token, due), (enqueued.Token, enqueued.ScheduledTime!.Value));
        Assert.Equal(
            PostgresTransportScheduledMessageStore.TokenPrefix + enqueued.DeliveryId,
            token);
        Assert.Equal(
            (enqueued.MessageId, enqueued.Address, enqueued.DeliveryId),
            (acknowledged.MessageId, acknowledged.Address, acknowledged.DeliveryId));
        Assert.Equal([token], recorder.Of(Scheduled).Select(f => f.Token));
        Assert.Empty(recorder.Of(ScheduleReleased));
    }

    [Fact]
    public async Task SchedulePublishAsync_Should_ReportEnqueuedWithTokenPerQueue_When_TwoQueuesSubscribe()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        await using var bus = await StartScheduledAsync(db, recorder);
        var due = TimeProvider.System.GetUtcNow().AddMinutes(-1);
        var message = new OrderCreated { OrderId = "scheduled" };
        string? token = null;

        // act
        await bus.DispatchAsync(
            async b => token = (await b.SchedulePublishAsync(message, due, TestToken)).Token);
        await recorder.WaitAsync(Acknowledged, 2, TestToken);

        // assert
        var enqueued = recorder.Of(Enqueued);
        var acknowledged = recorder.Of(Acknowledged);
        Assert.Equal(2, enqueued.Select(f => f.Address).Distinct().Count());
        Assert.Equal(
            [(token, due), (token, due)],
            enqueued.Select(f => (f.Token, f.ScheduledTime!.Value)));
        Assert.Equal(
            enqueued.Select(f => (f.MessageId, f.Queue)).Order(),
            acknowledged.Select(f => (f.MessageId, f.Queue)).Order());
        Assert.Equal([token], recorder.Of(Scheduled).Select(f => f.Token));
        Assert.Empty(recorder.Of(ScheduleReleased));
    }

    [Fact]
    public async Task CancelScheduledMessageAsync_Should_ReportScheduleCancelledWithToken_When_CopiesAreQueued()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        await using var bus = await StartScheduledAsync(db, recorder);
        var due = TimeProvider.System.GetUtcNow().AddDays(1);
        var message = new OrderCreated { OrderId = "cancelled" };
        string? token = null;
        await bus.DispatchAsync(
            async b => token = (await b.SchedulePublishAsync(message, due, TestToken)).Token);
        var cancelled = false;

        // act
        await bus.DispatchAsync(
            async b => cancelled = await b.CancelScheduledMessageAsync(token!, TestToken));

        // assert
        Assert.True(cancelled);
        Assert.Equal([token, token], recorder.Of(Enqueued).Select(f => f.Token));
        Assert.Equal([token], recorder.Of(ScheduleCancelled).Select(f => f.Token));
        Assert.Empty(recorder.Of(Acknowledged, Discarded, ScheduleReleased));
        Assert.Empty(await ReadQueuedAsync(db));
    }

    [Fact]
    public async Task QueueOverflowCleanup_Should_KeepTheNewestMessages_When_QueueExceedsItsLimit()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var bus = CreateBus(
            db,
            static _ => { },
            t => Configure(t, ContractTopology.UnconsumedQueue),
            static () => default);
        await bus.Runtime.StartAsync(TestToken);
        var transport = (PostgresMessagingTransport)bus.Transport;
        await InsertMessagesAsync(
            db,
            ("oldest", "NULL", "NULL"),
            ("leased", "gen_random_uuid()", "NULL"),
            ("newest", "NULL", "NULL"));
        var task = new QueueOverflowCleanupTask(
            transport.ConnectionManager,
            new PostgresSchemaOptions(),
            NullLogger.Instance,
            messageLimit: 1);

        // act
        await RunAsync(task);

        // assert
        Assert.Equal(["newest"], await ReadMessageIdsAsync(db));
    }

    [Fact]
    public async Task MessageCleanup_Should_DeleteTheMessage_When_ItHasExpired()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        await using var bus = CreateBus(
            db,
            static _ => { },
            t => Configure(t, ContractTopology.UnconsumedQueue),
            static () => default);
        await bus.Runtime.StartAsync(TestToken);
        var transport = (PostgresMessagingTransport)bus.Transport;
        await InsertMessagesAsync(
            db,
            ("expired", "NULL", "now() - INTERVAL '1 hour'"),
            ("current", "NULL", "NULL"));
        var task = new MessageCleanupTask(
            transport.ConnectionManager,
            new PostgresSchemaOptions(),
            NullLogger.Instance);

        // act
        await RunAsync(task);

        // assert
        Assert.Equal(["current"], await ReadMessageIdsAsync(db));
    }

    [Fact]
    public async Task SchedulePublishAsync_Should_ReportOwnDeliveryIdPerCopy_When_TwoQueuesSubscribe()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        await using var bus = await StartScheduledAsync(db, recorder);
        var due = TimeProvider.System.GetUtcNow().AddDays(1);
        var message = new OrderCreated { OrderId = "scheduled" };
        string? token = null;

        // act
        await bus.DispatchAsync(
            async b => token = (await b.SchedulePublishAsync(message, due, TestToken)).Token);

        // assert
        var ids = recorder.Of(Enqueued).Select(f => f.DeliveryId!).Order().ToArray();
        Assert.Equal(2, ids.Distinct().Count());
        Assert.Equal(
            token![PostgresTransportScheduledMessageStore.TokenPrefix.Length..].Split(',').Order(),
            ids);
    }

    [Fact]
    public async Task SchedulePublishAsync_Should_ReportInsideTheDispatchScope_When_MessageIsStored()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var listener = new DispatchScopeListener();
        await using var bus = CreateBus(
            db,
            b => b.AddDiagnosticEventListener(listener)
                .AddEventHandler<FirstOrderHandler>()
                .AddEventHandler<SecondOrderHandler>(),
            static _ => { },
            static () => default);
        await bus.Runtime.StartAsync(TestToken);
        var due = TimeProvider.System.GetUtcNow().AddDays(1);
        var message = new OrderCreated { OrderId = "scheduled" };

        // act
        await bus.DispatchAsync(async b => await b.SchedulePublishAsync(message, due, TestToken));

        // assert
        Assert.Equal(["Open", "Enqueued", "Enqueued", "Scheduled", "Close"], listener.Entries);
    }

    [Fact]
    public async Task StopAsync_Should_ReportReleasedWithTheDeliveryId_When_HandlerIsInterrupted()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var gate = new BatchGate();
        await using var bus = await StartBatchAsync(db, recorder, gate, maxConcurrency: 1);
        await PublishAsync(bus, "blocked");
        await gate.Blocked.Task.WaitAsync(s_timeout, TestToken);

        // act
        await bus.Runtime.StopAsync(TestToken);
        await recorder.WaitAsync(Released, Queue, 1, TestToken);

        // assert
        var enqueued = recorder.Of(Enqueued).Single();
        var released = Assert.Single(recorder.Of(Released));
        Assert.Equal(
            (enqueued.DeliveryId, Broker(db), enqueued.Address),
            (released.DeliveryId, released.Broker, released.Address));
        Assert.Null(released.MessageId);
        Assert.Empty(recorder.Of(SettlementSkipped, Acknowledged));
    }

    [Fact]
    public async Task StopAsync_Should_ReportReleasedForEveryLeasedCopy_When_CopiesRunFromTwoReads()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var gate = new BatchGate();
        await using var bus = await StartBatchAsync(db, recorder, gate, maxConcurrency: 2);
        // the second copy is read once the first message has made room for it
        await PublishAsync(bus, "first");
        await gate.First.Task.WaitAsync(s_timeout, TestToken);
        await PublishAsync(bus, "blocked");
        await PublishAsync(bus, "blocked");
        gate.Open.SetResult();
        await recorder.WaitAsync(HandlerStarted, 3, TestToken);

        // act
        await bus.Runtime.StopAsync(TestToken);
        await recorder.WaitAsync(Released, Queue, 2, TestToken);

        // assert
        var copies = recorder.Of(Enqueued).Select(f => f.DeliveryId).ToArray();
        Assert.Equal(copies[1..].Order(), recorder.Of(Released).Select(f => f.DeliveryId).Order());
        Assert.Equal([(OrdersQueue, 0), (OrdersQueue, 0)], await ReadQueuedAsync(db));
    }

    [Fact]
    public async Task StopAsync_Should_ReportNoSecondSettlement_When_OtherCopiesAreSettled()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var gate = new BatchGate();
        await using var bus = await StartBatchAsync(db, recorder, gate, maxConcurrency: 3);
        // the three copies are queued while the first one is handled
        await PublishAsync(bus, "first");
        await gate.First.Task.WaitAsync(s_timeout, TestToken);
        await PublishAsync(bus, "handled");
        await PublishAsync(bus, Poison);
        await PublishAsync(bus, "blocked");
        gate.Open.SetResult();
        await gate.Blocked.Task.WaitAsync(s_timeout, TestToken);
        await recorder.WaitAsync(Acknowledged, Queue, 2, TestToken);
        await recorder.WaitAsync(Released, Queue, 1, TestToken);

        // act
        await bus.Runtime.StopAsync(TestToken);
        await recorder.WaitAsync(Released, Queue, 2, TestToken);

        // assert
        var copies = recorder.Of(Enqueued).Select(f => f.DeliveryId).ToArray();
        Assert.Equal(copies[..2].Order(), recorder.Of(Acknowledged).Select(f => f.DeliveryId).Order());
        Assert.Equal(copies[2..], recorder.Of(Released).Select(f => f.DeliveryId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Receive_Should_ReportOneDeliveryId_When_CopyMovesToAConsumedErrorQueue(bool swept)
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        var middleware = new PoisonMiddleware();
        await using var bus = await StartAsync(db, recorder, middleware, ErrorQueueMode.Consumed);
        await SetMaxDeliveryCountAsync(db, 1);

        // act
        // the swept copy has used up its deliveries, the published one does so in the endpoint
        await (swept ? InsertExhaustedMessageAsync(db, "swept") : PublishAsync(bus, Poison));
        await recorder.WaitAsync(Acknowledged, ErrorQueue, 1, TestToken);
        await recorder.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        var reports = CopyReports(recorder);
        var copy = Assert.Single(reports.Select(f => (f.DeliveryId, f.Broker)).Distinct());
        Assert.True(Guid.TryParseExact(copy.DeliveryId, "D", out _));
        Assert.Equal(Broker(db), copy.Broker);
        Assert.Single(reports, f => f.Kind is Enqueued && f.Queue == ErrorQueue);
    }

    [Fact]
    public async Task PublishAsync_Should_ReportTheSameIdAndBrokerOnBothHosts_When_HostsShareTheDatabase()
    {
        // arrange
        await using var db = await CreateDatabaseAsync();
        var consumerFacts = new DeliveryRecorder();
        var publisherFacts = new DeliveryRecorder();
        await using var consumer = await StartAsync(
            db,
            consumerFacts,
            new PoisonMiddleware(failures: 0),
            ErrorQueueMode.Default);
        await using var publisher = CreateBus(
            db,
            b => b.AddDiagnosticEventListener(publisherFacts),
            static _ => { },
            static () => default);
        await publisher.Runtime.StartAsync(TestToken);

        // act
        await PublishAsync(publisher, "shared");
        await consumerFacts.WaitAsync(Acknowledged, Queue, 1, TestToken);

        // assert
        var enqueued = publisherFacts.Of(Enqueued).Single();
        var acknowledged = consumerFacts.Of(Acknowledged).Single();
        Assert.NotNull(enqueued.DeliveryId);
        Assert.Equal(
            (enqueued.DeliveryId, enqueued.Broker),
            (acknowledged.DeliveryId, acknowledged.Broker));
        Assert.Equal(Broker(db), acknowledged.Broker);
    }

    [Fact]
    public async Task PublishAsync_Should_ReportOwnBrokerPerDatabase_When_AddressesAreEqual()
    {
        // arrange
        await using var firstDb = await CreateDatabaseAsync();
        await using var secondDb = await CreateDatabaseAsync();
        var first = new DeliveryRecorder();
        var second = new DeliveryRecorder();
        var middleware = new PoisonMiddleware(failures: 0);
        await using var firstBus =
            await StartAsync(firstDb, first, middleware, ErrorQueueMode.Default);
        await using var secondBus =
            await StartAsync(secondDb, second, middleware, ErrorQueueMode.Default);

        // act
        await PublishAsync(firstBus, "first");
        await PublishAsync(secondBus, "second");

        // assert
        var firstCopy = first.Of(Enqueued).Single();
        var secondCopy = second.Of(Enqueued).Single();
        Assert.Equal(firstCopy.Address, secondCopy.Address);
        Assert.Equal(Broker(firstDb), firstCopy.Broker);
        Assert.Equal(Broker(secondDb), secondCopy.Broker);
    }

    [Theory]
    [InlineData(
        "Host=db.internal;Port=6432;Database=orders;Username=admin;Password=secret",
        "postgres://db.internal:6432/orders?schema=public&prefix=mocha_")]
    [InlineData(
        "Server=db.internal;User Id=admin;Password='p@ss;Database=other';DB=orders",
        "postgres://db.internal:5432/orders?schema=public&prefix=mocha_")]
    [InlineData(
        "Host=db.internal;Username=admin;Password=secret",
        "postgres://db.internal:5432/?schema=public&prefix=mocha_")]
    public void Broker_Should_NameServerAndDatabaseWithoutCredentials_When_ConnectionStringIsRead(
        string connectionString,
        string expected)
    {
        // arrange & act
        var (_, transport, _) = PostgresBusFixture.CreateTopologyWithTransport(
            t => t.ConnectionString(connectionString));

        // assert
        Assert.Equal(expected, transport.Broker);
    }

    [Fact]
    public void Broker_Should_NameSchemaAndTablePrefix_When_TheyAreConfigured()
    {
        // arrange & act
        var (_, transport, _) = PostgresBusFixture.CreateTopologyWithTransport(
            t =>
            {
                var descriptor = (IMessagingDescriptor<PostgresTransportConfiguration>)t;
                var options = descriptor.Extend().Configuration.SchemaOptions;
                options.Schema = "billing";
                options.TablePrefix = "bus_";
            });

        // assert
        Assert.Equal(
            "postgres://localhost:5432/mocha_test?schema=billing&prefix=bus_",
            transport.Broker);
    }

    private Task<DatabaseContext> CreateDatabaseAsync()
        => fixture.CreateDatabaseAsync($"contract_{Guid.NewGuid():N}");

    private async Task<ContractBus> StartAsync(
        DatabaseContext db,
        IMessagingDiagnosticEventListener listener,
        PoisonMiddleware middleware,
        ErrorQueueMode errorQueue)
    {
        var bus = CreateBus(
            db,
            b =>
            {
                b.AddDiagnosticEventListener(listener).AddEventHandler<FirstOrderHandler>();

                if (errorQueue == ErrorQueueMode.Consumed)
                {
                    b.AddConsumer<OrderErrorConsumer>();
                }
            },
            t =>
            {
                t.UseReceive(middleware.Create(), after: PostgresReceiveMiddlewares.Parsing.Key);
                var endpoint = t.Endpoint(OrdersQueue).Handler<FirstOrderHandler>().MaxConcurrency(1);

                if (errorQueue == ErrorQueueMode.Disabled)
                {
                    endpoint.DisableFaultEndpoint();
                }

                if (errorQueue == ErrorQueueMode.Consumed)
                {
                    t.Queue(OrdersErrorQueue).Kind(ReceiveEndpointKind.Error).Consumer<OrderErrorConsumer>();
                }
            },
            static () => default);

        await bus.Runtime.StartAsync(TestToken);
        return bus;
    }

    private static async Task<ContractBus> StartScheduledAsync(
        DatabaseContext db,
        DeliveryRecorder recorder)
    {
        var bus = CreateBus(
            db,
            b => b.AddDiagnosticEventListener(recorder)
                .AddEventHandler<FirstOrderHandler>()
                .AddEventHandler<SecondOrderHandler>()
                .AddRequestHandler<PaymentHandler>(),
            static _ => { },
            static () => default);

        await bus.Runtime.StartAsync(TestToken);
        return bus;
    }

    private static async Task<ContractBus> StartBatchAsync(
        DatabaseContext db,
        DeliveryRecorder recorder,
        BatchGate gate,
        int maxConcurrency)
    {
        var middleware = new PoisonMiddleware(failures: 1);
        var bus = CreateBus(
            db,
            b =>
            {
                b.Services.AddSingleton(gate);
                b.AddDiagnosticEventListener(recorder).AddEventHandler<BatchOrderHandler>();
            },
            t =>
            {
                t.UseReceive(middleware.Create(), after: PostgresReceiveMiddlewares.Parsing.Key);
                t.Endpoint(OrdersQueue).Handler<BatchOrderHandler>().MaxConcurrency(maxConcurrency);
            },
            static () => default);

        await bus.Runtime.StartAsync(TestToken);
        return bus;
    }

    private static DeliveryFact[] CopyReports(DeliveryRecorder recorder)
        =>
        [
            .. recorder.Facts
                .Where(f => f.Address is not null)
                .Where(f => f.Kind is not (ReceiverStarted or ReceiverStopped))
        ];

    private static string Broker(DatabaseContext db)
    {
        var connection = new NpgsqlConnectionStringBuilder(db.ConnectionString);
        return $"postgres://{connection.Host}:{connection.Port}/{db.DatabaseName}"
            + "?schema=public&prefix=mocha_";
    }

    private static async Task<string[]> ReadMessageIdsAsync(DatabaseContext db)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT headers ->> 'messageId' FROM mocha_message ORDER BY sent_time";
        await using var reader = await command.ExecuteReaderAsync(TestToken);
        var messageIds = new List<string>();
        while (await reader.ReadAsync(TestToken))
        {
            messageIds.Add(reader.GetString(0));
        }

        return [.. messageIds];
    }

    private static ContractBus CreateBus(
        DatabaseContext db,
        Action<IMessageBusHostBuilder> configure,
        Action<IPostgresMessagingTransportDescriptor> configureTransport,
        Func<ValueTask> cleanup)
    {
        var builder = new ServiceCollection().AddMessageBus();
        configure(builder);
        builder.AddPostgres(
            t =>
            {
                t.ConnectionString(db.ConnectionString);
                configureTransport(t);
            });

        return new ContractBus(builder.Services.BuildServiceProvider(), cleanup);
    }

    internal static void Configure(
        IPostgresMessagingTransportDescriptor transport,
        ContractTopology topology)
    {
        switch (topology)
        {
            case ContractTopology.UnconsumedQueue:
                transport.DeclareQueue(UnconsumedQueue);
                transport
                    .DispatchEndpoint("contract-unconsumed-dispatch")
                    .ToQueue(UnconsumedQueue)
                    .Send<ProcessPayment>();
                break;

            case ContractTopology.UnhandledMessage:
                transport.Endpoint(OrdersQueue).Handler<FirstOrderHandler>();
                transport
                    .DispatchEndpoint("contract-unhandled-dispatch")
                    .ToQueue(OrdersQueue)
                    .Send<ProcessPayment>();
                break;

            case ContractTopology.NoErrorQueue:
                transport.Endpoint(OrdersQueue).Handler<FailingOrderHandler>().DisableFaultEndpoint();
                break;

            case ContractTopology.UnconsumedErrorQueue:
                transport.Endpoint(OrdersQueue).Handler<FailingOrderHandler>();
                break;

            case ContractTopology.ReturningHandlerErrorQueue:
                transport.Endpoint(OrdersQueue).Handler<ReturningOrderHandler>();
                break;

            case ContractTopology.ConsumedErrorQueue:
                transport.Endpoint(OrdersQueue).Handler<FailingOrderHandler>();
                transport
                    .Queue(OrdersErrorQueue)
                    .Kind(ReceiveEndpointKind.Error)
                    .Consumer<OrderErrorConsumer>();
                break;

            case ContractTopology.SharedQueue:
                transport
                    .Endpoint(OrdersQueue)
                    .Handler<FirstOrderHandler>()
                    .Handler<OutageOrderHandler>();
                transport
                    .Queue(OrdersErrorQueue)
                    .Kind(ReceiveEndpointKind.Error)
                    .Consumer<OrderErrorConsumer>();
                break;

            case ContractTopology.UnhandledSubscription:
                transport.DeclareTopic(OrdersTopic);
                transport.Endpoint(OrdersQueue).Handler<FirstOrderHandler>();
                transport.Endpoint(PaymentsQueue).Handler<PaymentHandler>();
                // Subscriptions are added before the endpoints declare their queues.
                transport.DeclareQueue(OrdersQueue);
                transport.DeclareQueue(PaymentsQueue);
                transport.DeclareSubscription(OrdersTopic, OrdersQueue);
                transport.DeclareSubscription(OrdersTopic, PaymentsQueue);
                transport
                    .DispatchEndpoint("contract-orders-dispatch")
                    .ToTopic(OrdersTopic)
                    .Publish<OrderCreated>();
                break;
        }
    }

    // Lets the held message end. The endpoint handles one message at a time, so the next one is
    // only read once the held one is settled.
    private static async Task SettleTheHeldMessageAsync(
        ContractBus bus,
        DeliveryRecorder recorder,
        LeaseGate gate)
    {
        await PublishAsync(bus, "next");
        var nextId = recorder.Of(TransportSending)[1].MessageId;
        gate.Open.SetResult();
        await recorder.WaitAsync(
            facts => facts.Any(f => f.Kind == Acknowledged && f.MessageId == nextId),
            TestToken);
    }

    private static async Task<Guid> GiveLeaseToAnotherConsumerAsync(DatabaseContext db)
    {
        var consumerId = Guid.NewGuid();
        await ExecuteAsync(db, $"UPDATE mocha_message SET consumer_id = '{consumerId}'");
        return consumerId;
    }

    private static async Task<Guid?[]> ReadLeasesAsync(DatabaseContext db)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT consumer_id FROM mocha_message";
        await using var reader = await command.ExecuteReaderAsync(TestToken);
        var leases = new List<Guid?>();
        while (await reader.ReadAsync(TestToken))
        {
            leases.Add(reader.IsDBNull(0) ? null : reader.GetGuid(0));
        }

        return [.. leases];
    }

    private static Task RunAsync(PostgresBackgroundTask task)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var execute = task.GetType().GetMethod("ExecuteAsync", flags)!;
        return (Task)execute.Invoke(task, [TestToken])!;
    }

    private static Task InsertMessagesAsync(
        DatabaseContext db,
        params (string MessageId, string ConsumerId, string ExpirationTime)[] messages)
    {
        var values = string.Join(
            ", ",
            messages.Select(
                (m, i) => $"('{m.MessageId}', ({m.ConsumerId})::uuid, ({m.ExpirationTime})::timestamptz, {i})"));

        return ExecuteAsync(
            db,
            $"""
            INSERT INTO mocha_message
                (body, headers, queue_id, consumer_id, expiration_time, sent_time, scheduled_time)
            SELECT
                '\x7b7d',
                jsonb_build_object('messageId', v.id),
                q.id,
                v.consumer_id,
                v.expiration_time,
                now() + v.position * INTERVAL '1 second',
                now() + INTERVAL '1 day'
            FROM (VALUES {values}) AS v(id, consumer_id, expiration_time, position)
            JOIN mocha_queue q ON q.name = '{UnconsumedQueue}'
            """);
    }

    private static string[] SweptFacts(DeliveryRecorder recorder)
        =>
        [
            .. recorder.Facts
                .Where(f => f.MessageId == "swept")
                .Select(f => $"{f.Kind} {f.Queue}")
        ];

    internal static Task InsertExhaustedMessageAsync(DatabaseContext db, string messageId)
    {
        return ExecuteAsync(
            db,
            $$"""
            INSERT INTO mocha_message (body, headers, queue_id, delivery_count, last_delivered)
            SELECT '\x7b7d', '{"messageId":"{{messageId}}"}', id, 10, now() - INTERVAL '1 hour'
            FROM mocha_queue
            WHERE name = '{{OrdersQueue}}';
            SELECT pg_notify('mocha_queue_changed', '{{OrdersQueue}}');
            """);
    }

    // Returns the delivery ids of the rows, which one sweep takes together.
    private static async Task<string[]> InsertExhaustedRowsAsync(
        DatabaseContext db,
        params (string Headers, string? ErrorReason)[] rows)
    {
        var values = string.Join(
            ", ",
            rows.Select(
                (row, i) =>
                {
                    var error = row.ErrorReason is null ? "NULL" : $"'{row.ErrorReason}'";
                    return $"('{row.Headers}'::jsonb, {error}::jsonb, {i})";
                }));

        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            INSERT INTO mocha_message
                (body, headers, queue_id, delivery_count, last_delivered, error_reason)
            SELECT '\x7b7d', v.headers, q.id, 10, now() - INTERVAL '1 hour', v.error_reason
            FROM (VALUES {values}) AS v(headers, error_reason, position)
            JOIN mocha_queue q ON q.name = '{OrdersQueue}'
            ORDER BY v.position
            RETURNING transport_message_id;
            SELECT pg_notify('mocha_queue_changed', '{OrdersQueue}');
            """;
        await using var reader = await command.ExecuteReaderAsync(TestToken);
        var ids = new List<string>();
        while (await reader.ReadAsync(TestToken))
        {
            ids.Add(reader.GetGuid(0).ToString("D"));
        }

        return [.. ids];
    }

    // The headers nest deeper than the parser reads them.
    private static string UnreadableHeaders(string properties)
        => "{" + properties + "\"nested\":" + new string('[', 100) + new string(']', 100) + "}";

    private static string[] RowFacts(DeliveryRecorder recorder, string deliveryId)
        =>
        [
            .. recorder.Facts
                .Where(f => f.DeliveryId == deliveryId)
                .Select(f => $"{f.Kind} {f.Queue}")
        ];

    private static Task SetMaxDeliveryCountAsync(DatabaseContext db, int maxDeliveryCount)
        => ExecuteAsync(
            db,
            $"ALTER TABLE mocha_message ALTER COLUMN max_delivery_count SET DEFAULT {maxDeliveryCount}");

    private static Task MakeMessagesDueAsync(DatabaseContext db)
        => ExecuteAsync(
            db,
            $"""
            UPDATE mocha_message
            SET last_delivered = now() - INTERVAL '3 hours'
            WHERE last_delivered IS NOT NULL;
            SELECT pg_notify('mocha_queue_changed', '{OrdersQueue}');
            """);

    private static async Task ExecuteAsync(DatabaseContext db, string sql)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(TestToken);
    }

    private static async Task<(string Queue, int DeliveryCount)[]> ReadQueuedAsync(DatabaseContext db)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT q.name, m.delivery_count
            FROM mocha_message m
            JOIN mocha_queue q ON q.id = m.queue_id
            WHERE m.consumer_id IS NULL
            ORDER BY q.name, m.delivery_count
            """;
        await using var reader = await command.ExecuteReaderAsync(TestToken);
        var messages = new List<(string, int)>();
        while (await reader.ReadAsync(TestToken))
        {
            messages.Add((reader.GetString(0), reader.GetInt32(1)));
        }

        return [.. messages];
    }

    private enum ErrorQueueMode
    {
        Default,
        Disabled,
        Consumed
    }

    public sealed class HandlerGate
    {
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class BlockingOrderHandler(HandlerGate gate) : IEventHandler<OrderCreated>
    {
        public async ValueTask HandleAsync(OrderCreated message, CancellationToken cancellationToken)
        {
            gate.Entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    public sealed class BatchGate
    {
        public TaskCompletionSource First { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Open { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Blocked { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class BatchOrderHandler(BatchGate gate) : IEventHandler<OrderCreated>
    {
        public async ValueTask HandleAsync(
            OrderCreated message,
            CancellationToken cancellationToken)
        {
            if (message.OrderId == "first")
            {
                gate.First.TrySetResult();
                await gate.Open.Task.WaitAsync(cancellationToken);
            }
            else if (message.OrderId == "blocked")
            {
                gate.Blocked.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
        }
    }

    private sealed class DispatchScopeListener
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly ConcurrentQueue<string> _entries = new();

        public string[] Entries => [.. _entries];

        public override IDisposable Dispatch(IDispatchContext context)
        {
            _entries.Enqueue("Open");
            return new Scope(_entries);
        }

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind is Enqueued or Scheduled)
            {
                _entries.Enqueue(delivery.Kind.ToString());
            }
        }

        private sealed class Scope(ConcurrentQueue<string> entries) : IDisposable
        {
            public void Dispose() => entries.Enqueue("Close");
        }
    }

    private sealed class ErrorQueueGate(
        DeliveryRecorder recorder,
        CancellationToken cancellationToken)
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly ManualResetEventSlim _released = new();

        public void Release() => _released.Set();

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind is Enqueued && delivery.Address?.AbsolutePath == ErrorQueue)
            {
                _released.Wait(s_timeout, cancellationToken);
            }

            recorder.OnDelivery(delivery);
        }
    }

    private sealed class LeaseGate
    {
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Open { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // With a gate, a message whose body says "held" waits there before it goes on or fails.
    private sealed class PoisonMiddleware(int failures = int.MaxValue, LeaseGate? gate = null)
    {
        private int _remaining = failures;

        public ReceiveMiddlewareConfiguration Create()
        {
            return new ReceiveMiddlewareConfiguration(
                (factoryContext, next) =>
                    factoryContext.Endpoint.Name != OrdersQueue
                        ? next
                        : async context =>
                        {
                            if (gate is not null
                                && context.Envelope!.Body.Span.IndexOf("held"u8) >= 0)
                            {
                                gate.Entered.TrySetResult();
                                await gate.Open.Task.WaitAsync(context.CancellationToken);
                            }

                            if (context.Envelope is { } envelope
                                && envelope.Body.Span.IndexOf("poison"u8) >= 0
                                && Interlocked.Decrement(ref _remaining) >= 0)
                            {
                                throw new InvalidOperationException("The receive pipeline failed.");
                            }

                            await next(context);
                        },
                "contract-poison");
        }
    }
}
