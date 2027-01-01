using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Outbox;
using Mocha.Testing;
using Mocha.Transport.InMemory;
using Mocha.Transport.Postgres;
using Npgsql;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

public sealed class HarnessOutboxTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Waiting = "harness.WaitUntilIdleAsync";

    private const string RelayFailed =
        "  HarnessOutboxTests.OrderPlaced  published outside a handler\n"
        + "  └─ committed to the outbox, not sent; the relay failed: The broker is unreachable.";

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task Published_Should_BeViaOutbox_When_TheTransactionCommits(Transport transport)
    {
        // arrange
        var gate = new Gate { Holds = true };
        await using var host = await StartAsync(
            transport,
            bus =>
            {
                bus.Services.AddSingleton(gate);
                bus.AddEventHandler<OrderPlacedHandler>();
            });

        // act
        await PublishInTransactionAsync(host, new OrderPlaced(1));
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);
        await gate.Entered.Task.WaitAsync(TestToken);
        var completedWhileHandling = wait.IsCompleted;
        gate.Release.SetResult();
        await wait;

        // assert
        Assert.False(completedWhileHandling);
        var published = Assert.Single(host.Harness.Published<OrderPlaced>());
        Assert.True(published.ViaOutbox);
        Assert.Single(host.Harness.Consumed<OrderPlaced>());
        Assert.Equal(
            "HarnessOutboxTests.OrderPlaced  published, via outbox\n"
            + "  {\"Id\":1}\n"
            + "└─ OrderPlacedHandler  consumed, attempt 1",
            host.Harness.ToString());
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task Published_Should_NotBeViaOutbox_When_TheHostHasNoOutbox(Transport transport)
    {
        // arrange
        await using var host = await StartAsync(transport, HandleOrders, useOutbox: false);

        // act
        await PublishInTransactionAsync(host, new OrderPlaced(1));
        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.False(Assert.Single(host.Harness.Published<OrderPlaced>()).ViaOutbox);
        Assert.Single(host.Harness.Consumed<OrderPlaced>());
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task Sent_Should_BeViaOutbox_When_TheTransactionCommits(Transport transport)
    {
        // arrange
        await using var host = await StartAsync(
            transport,
            bus => bus.AddRequestHandler<ShipOrderHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        await bus.SendAsync(new ShipOrder(1), TestToken);
        await transaction.CommitAsync(TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.True(Assert.Single(host.Harness.Sent<ShipOrder>()).ViaOutbox);
        Assert.Equal(
            "HarnessOutboxTests.ShipOrder  sent, via outbox\n"
            + "  {\"Id\":1}\n"
            + "└─ ShipOrderHandler  consumed, attempt 1",
            host.Harness.ToString());
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task Consumed_Should_KeepTheHeaders_When_TheMessagesGoThroughTheOutbox(
        Transport transport)
    {
        // arrange
        await using var host = await StartAsync(
            transport,
            bus =>
            {
                HandleOrders(bus);
                bus.AddRequestHandler<ShipOrderHandler>();
            });
        await using var scope = host.Services.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        var published = new PublishOptions { Headers = new() { ["tenant"] = "north" } };
        var sent = new SendOptions { Headers = new() { ["priority"] = "high" } };

        // act
        await bus.PublishAsync(new OrderPlaced(1), published, TestToken);
        await bus.SendAsync(new ShipOrder(1), sent, TestToken);
        await transaction.CommitAsync(TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        var placed = Assert.Single(host.Harness.Consumed<OrderPlaced>());
        var shipped = Assert.Single(host.Harness.Consumed<ShipOrder>());
        Assert.Equal("north", placed.Envelope.Headers!.GetValue("tenant"));
        Assert.Equal("high", shipped.Envelope.Headers!.GetValue("priority"));
    }

    [Fact]
    public async Task Consumed_Should_HoldTheMessage_When_TheModelRenamesTheOutboxTableAndColumns()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var host = await AcceptanceHost.StartAsync(
            (services, bus) =>
            {
                services.AddMessageBusTestHarness();
                services.AddSingleton(new Gate());
                services.AddDbContext<RenamedOutboxDbContext>(
                    o => o.UseTestNpgsql(connectionString));
                bus.AddEntityFramework<RenamedOutboxDbContext>(ef => ef.UsePostgresOutbox())
                    .AddEventHandler<OrderPlacedHandler>()
                    .AddInMemory();
            },
            prepare: async provider =>
            {
                await using var scope = provider.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<RenamedOutboxDbContext>();
                await db.Database.EnsureCreatedAsync(TestToken);
            });
        var harness = host.Services.GetRequiredService<MessageBusTestHarness>();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RenamedOutboxDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        await bus.PublishAsync(new OrderPlaced(1), TestToken);
        await transaction.CommitAsync(TestToken);
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.True(Assert.Single(harness.Published<OrderPlaced>()).ViaOutbox);
        Assert.Single(harness.Consumed<OrderPlaced>());
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task Published_Should_BeEmpty_When_TheTransactionRollsBack(Transport transport)
    {
        // arrange
        await using var host = await StartAsync(transport, HandleOrders);
        await using var scope = host.Services.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        await bus.PublishAsync(new OrderPlaced(1), TestToken);
        await transaction.RollbackAsync(TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Empty(host.Harness.Published());
        Assert.Equal("Nothing was recorded.", host.Harness.ToString());
    }

    [Theory]
    [InlineData(Transport.InMemory, Staging.BusInTransaction)]
    [InlineData(Transport.InMemory, Staging.ContextSavedInTransaction)]
    [InlineData(Transport.InMemory, Staging.ContextNeverSaved)]
    [InlineData(Transport.Postgres, Staging.BusInTransaction)]
    [InlineData(Transport.Postgres, Staging.ContextSavedInTransaction)]
    [InlineData(Transport.Postgres, Staging.ContextNeverSaved)]
    public async Task Published_Should_BeEmpty_When_TheStagedMessageIsAbandoned(
        Transport transport,
        Staging staging)
    {
        // arrange
        await using var host = await StartAsync(transport, HandleOrders);

        // act
        // Disposing the scope disposes the context and with it the transaction that is open.
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            switch (staging)
            {
                case Staging.BusInTransaction:
                    await db.Database.BeginTransactionAsync(TestToken);
                    await bus.PublishAsync(new OrderPlaced(1), TestToken);
                    break;

                case Staging.ContextSavedInTransaction:
                    await db.Database.BeginTransactionAsync(TestToken);
                    await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
                    await db.SaveChangesAsync(TestToken);
                    break;

                default:
                    await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
                    break;
            }
        }

        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Empty(host.Harness.Published());
        Assert.Empty(host.Harness.Consumed());
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task Consumed_Should_BeEmpty_When_TheCommittedMessageExpiresBeforeTheRelay(
        Transport transport)
    {
        // arrange
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var host = await StartAsync(transport, HandleOrdersOn(clock));
        await using var scope = host.Services.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        var expiring = new PublishOptions { ExpirationTime = clock.GetUtcNow().AddMinutes(1) };
        await bus.PublishAsync(new OrderPlaced(1), expiring, TestToken);
        // The relay cannot read the row before the commit, so it has expired when the relay does.
        clock.Advance(TimeSpan.FromMinutes(2));

        // act
        await transaction.CommitAsync(TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Single(host.Harness.Published<OrderPlaced>());
        Assert.Empty(host.Harness.Consumed());
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task Published_Should_KeepTheEarlierMessage_When_RolledBackToASavepoint(
        Transport transport)
    {
        // arrange
        await using var host = await StartAsync(transport, HandleOrders);
        await using var scope = host.Services.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        await bus.PublishAsync(new OrderPlaced(1), TestToken);
        await transaction.CreateSavepointAsync("first", TestToken);
        await bus.PublishAsync(new OrderPlaced(2), TestToken);
        await transaction.RollbackToSavepointAsync("first", TestToken);
        await transaction.CommitAsync(TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Equal([1], host.Harness.Published<OrderPlaced>().Select(p => p.Message.Id));
        Assert.Equal([1], host.Harness.Consumed<OrderPlaced>().Select(c => c.Message.Id));
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task Published_Should_ListTheMessage_When_TheOpenTransactionCommits(
        Transport transport)
    {
        // arrange
        await using var host = await StartAsync(transport, HandleOrders);
        await using var scope = host.Services.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await bus.PublishAsync(new OrderPlaced(1), TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);
        var whileOpen = host.Harness.Published<OrderPlaced>();

        // act
        await transaction.CommitAsync(TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Empty(whileOpen);
        Assert.Single(host.Harness.Published<OrderPlaced>());
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task WaitUntilIdleAsync_Should_CoverTheSecondMessage_When_AHandlerPublishes(
        Transport transport)
    {
        // arrange
        var gate = new Gate { Holds = true };
        await using var host = await StartAsync(
            transport,
            bus =>
            {
                bus.Services.AddSingleton(gate);
                bus.AddEventHandler<ShippingHandler>();
                bus.AddEventHandler<OrderShippedHandler>();
            });

        // act
        await PublishInTransactionAsync(host, new OrderPlaced(1));
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);
        await gate.Entered.Task.WaitAsync(TestToken);
        var completedWhileHandling = wait.IsCompleted;
        gate.Release.SetResult();
        await wait;

        // assert
        Assert.False(completedWhileHandling);
        Assert.True(Assert.Single(host.Harness.Published<OrderShipped>()).ViaOutbox);
        Assert.Single(host.Harness.Consumed<OrderShipped>());
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task Replied_Should_HoldOneEntry_When_TheReplyGoesThroughTheOutbox(
        Transport transport)
    {
        // arrange
        await using var host = await StartAsync(
            transport,
            bus => bus.AddRequestHandler<ChargeCardHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var (_, bus) = Resolve(scope);

        // act
        await bus.RequestAsync(new ChargeCard(1), TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        var replied = Assert.Single(host.Harness.Replied());
        Assert.Equal(new CardCharged(1), replied.Message);
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task Scheduled_Should_HoldTheOnlyEntry_When_TheOutboxMessageIsForLater(
        Transport transport)
    {
        // arrange
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var host = await StartAsync(transport, HandleOrdersOn(clock));
        await using var scope = host.Services.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        var later = new PublishOptions { ScheduledTime = clock.GetUtcNow().AddHours(1) };

        // act
        await db.Outbox(bus).PublishAsync(new OrderPlaced(1), later, TestToken);
        await db.SaveChangesAsync(TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Equal(new OrderPlaced(1), Assert.Single(host.Harness.Scheduled()).Message);
        Assert.Empty(host.Harness.Published());
        Assert.Empty(host.Harness.Consumed());
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task WaitUntilIdleAsync_Should_NameTheFailure_When_TheRelayCannotSend(
        Transport transport)
    {
        // arrange
        await using var host = await StartAsync(transport, HandleOrders);
        FailDispatches(host, attempts: 1);
        await PublishInTransactionAsync(host, new OrderPlaced(1));
        await host.Events.SeenAsync(MessageDeliveryKind.OutboxRelayFailed, TestToken);

        // act
        var cancelled = await Assert.ThrowsAsync<OperationCanceledException>(
            () => host.Harness.WaitUntilIdleAsync(new CancellationToken(canceled: true)));
        // The relay holds the row locked until it has stored the retry delay.
        await MessageRows.MakeOutboxDueAsync(host.ConnectionString, TestToken);
        host.SignalRelay();
        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Equal(
            "The wait was cancelled while the host was still busy.\n\n" + RelayFailed,
            cancelled.Message);
        Assert.True(Assert.Single(host.Harness.Published<OrderPlaced>()).ViaOutbox);
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task AdvanceAsync_Should_SendTheMessage_When_TheRelayFailedOnATestClock(
        Transport transport)
    {
        // arrange
        await using var host = await StartAsync(
            transport,
            HandleOrdersOn(new FakeTimeProvider()));
        FailDispatches(host, attempts: 1);
        await PublishInTransactionAsync(host, new OrderPlaced(1));
        await host.Harness.WaitUntilIdleAsync(TestToken);
        var whileParked = host.Harness.Consumed<OrderPlaced>();
        var noRetry = await Assert.ThrowsAsync<MessageBusTestHarnessException>(
            () => host.Harness.AdvanceToNextRetryAsync<OrderPlaced>(TestToken));

        // act
        await host.Harness.AdvanceAsync(TimeSpan.FromSeconds(10), TestToken);

        // assert
        Assert.Empty(whileParked);
        Assert.Equal(
            "harness.AdvanceToNextRetryAsync<HarnessOutboxTests.OrderPlaced>() found no parked "
            + "retry of HarnessOutboxTests.OrderPlaced.\n"
            + "Parked instead:\n\n"
            + "  HarnessOutboxTests.OrderPlaced  outbox relay, due in 10 s",
            noRetry.Message);
        Assert.Single(host.Harness.Consumed<OrderPlaced>());
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task AdvanceAsync_Should_SendBothMessages_When_TheFirstOfTheTransactionFailed(
        Transport transport)
    {
        // arrange
        await using var host = await StartAsync(
            transport,
            HandleOrdersOn(new FakeTimeProvider()));
        FailFirstDispatch(host);
        await using var scope = host.Services.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await bus.PublishAsync(new OrderPlaced(1), TestToken);
        await bus.PublishAsync(new OrderPlaced(2), TestToken);
        await transaction.CommitAsync(TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);
        var whileParked = host.Harness.Consumed<OrderPlaced>();

        // act
        await host.Harness.AdvanceAsync(TimeSpan.FromSeconds(10), TestToken);

        // assert
        Assert.Empty(whileParked);
        Assert.Equal([1, 2], host.Harness.Published<OrderPlaced>().Select(p => p.Message.Id));
        Assert.Equal(
            [1, 2],
            host.Harness.Consumed<OrderPlaced>().Select(c => c.Message.Id).Order());
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task AdvanceAsync_Should_NameTheParkedRelay_When_ARowWaitsForItsOrderingKey(
        Transport transport)
    {
        // arrange
        var clock = new FakeTimeProvider();
        await using var host = await StartAsync(
            transport,
            bus =>
            {
                HandleOrdersOn(clock)(bus);
                bus.AddMessage<OrderPlaced>(
                    m => m.UseOutboxOrderingKey<OrderPlaced>(_ => "orders"));
            });
        FailFirstDispatch(host);
        await PublishInTransactionAsync(host, new OrderPlaced(1));
        await host.Harness.WaitUntilIdleAsync(TestToken);
        await PublishInTransactionAsync(host, new OrderPlaced(2));

        // act
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => host.Harness.AdvanceAsync(
                TimeSpan.FromSeconds(10),
                new CancellationToken(true)));
        // The test moves the clock itself, which sends both rows.
        clock.Advance(TimeSpan.FromSeconds(10));
        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Equal(
            "The wait was cancelled while the host was still busy.\n\n"
            + "  HarnessOutboxTests.OrderPlaced  published outside a handler\n"
            + "  └─ outbox relay parked, due in 10 s\n"
            + "  HarnessOutboxTests.OrderPlaced  published outside a handler\n"
            + "  └─ committed to the outbox, not sent",
            error.Message);
        Assert.Equal(
            [1, 2],
            host.Harness.Consumed<OrderPlaced>().Select(c => c.Message.Id).Order());
    }

    [Theory]
    [InlineData(Transport.InMemory, 4)]
    [InlineData(Transport.InMemory, 10)]
    [InlineData(Transport.Postgres, 4)]
    [InlineData(Transport.Postgres, 10)]
    public async Task AdvanceAsync_Should_SendAtTheDueTime_When_TheClockMovedAtTheReport(
        Transport transport,
        int seconds)
    {
        // arrange
        var clock = new FakeTimeProvider();
        // The relay reports its failure before it stores the due time and arms its poll.
        var relay = new MoveClockAtRelayFailure(clock, TimeSpan.FromSeconds(seconds));
        await using var host = await StartAsync(
            transport,
            bus =>
            {
                HandleOrdersOn(clock)(bus);
                bus.AddDiagnosticEventListener(relay);
            });
        FailDispatches(host, attempts: 1);
        await PublishInTransactionAsync(host, new OrderPlaced(1));
        await relay.Moved.Task.WaitAsync(TestToken);

        // act
        await host.Harness.AdvanceAsync(TimeSpan.FromSeconds(10 - seconds), TestToken);

        // assert
        // Read first: it throws when the host still has work.
        var consumed = host.Harness.Consumed<OrderPlaced>();
        Assert.Equal(relay.Due, await relay.RelayedAt.Task.WaitAsync(TestToken));
        Assert.Single(consumed);
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task Verify_Should_Throw_When_ACommittedMessageIsNotSent(Transport transport)
    {
        // arrange
        await using var host = await StartAsync(transport, HandleOrders);
        FailDispatches(host, attempts: int.MaxValue);
        await PublishInTransactionAsync(host, new OrderPlaced(1));
        await host.Events.SeenAsync(MessageDeliveryKind.OutboxRelayFailed, TestToken);

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);

        // assert
        Assert.Equal(
            "The test ended while the host was still busy.\n\n" + RelayFailed,
            error.Message);
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task Verify_Should_Pass_When_TheTransactionRolledBack(Transport transport)
    {
        // arrange
        await using var host = await StartAsync(transport, HandleOrders);
        await using var scope = host.Services.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await bus.PublishAsync(new OrderPlaced(1), TestToken);
        await transaction.RollbackAsync(TestToken);

        // act
        var error = Record.Exception(host.Harness.Verify);

        // assert
        Assert.Null(error);
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task Harness_Should_Throw_When_TheConnectionIsLostDuringCommit(Transport transport)
    {
        // arrange
        await using var host = await StartAsync(transport, HandleOrders);
        await TerminateCommitsAsync(host.ConnectionString);
        await using var scope = host.Services.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await bus.PublishAsync(new OrderPlaced(1), TestToken);
        var commit = await Record.ExceptionAsync(() => transaction.CommitAsync(TestToken));

        // act
        var wait = await Assert.ThrowsAsync<MessageBusTestHarnessException>(
            () => host.Harness.WaitUntilIdleAsync(TestToken));
        var list = Record.Exception(host.Harness.Published<OrderPlaced>);
        var verify = Record.Exception(host.Harness.Verify);

        // assert
        const string reason = "57P01: terminating connection due to administrator command";
        Assert.Equal(Unknown(Waiting, reason), wait.Message);
        Assert.Equal(
            Unknown("harness.Published<HarnessOutboxTests.OrderPlaced>()", reason),
            list?.Message);
        Assert.Equal(Unknown("harness.Verify", reason), verify?.Message);
        Assert.Same(commit, wait.InnerException);
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task WaitUntilIdleAsync_Should_Return_When_TheRelaySendsAnUnknownMessage(
        Transport transport)
    {
        // arrange
        await using var host = await StartAsync(transport, HandleOrders);
        await using var connection = new NpgsqlConnection(host.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var transaction = await connection.BeginTransactionAsync(TestToken);
        await PublishAsync(host, connection, transaction, new OrderPlaced(1));
        var unknown = await Assert.ThrowsAsync<MessageBusTestHarnessException>(
            () => host.Harness.WaitUntilIdleAsync(TestToken));

        // act
        await transaction.CommitAsync(TestToken);
        // EF Core does not see this commit, so the relay has to be told.
        host.SignalRelay();
        await host.Events.SeenAsync(MessageDeliveryKind.OutboxRelayed, TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Equal(
            Unknown(Waiting, "the transaction was still open when its DbContext was disposed"),
            unknown.Message);
        Assert.True(Assert.Single(host.Harness.Published<OrderPlaced>()).ViaOutbox);
        Assert.Single(host.Harness.Consumed<OrderPlaced>());
    }

    [Theory]
    [InlineData(Transport.InMemory, false)]
    [InlineData(Transport.InMemory, true)]
    [InlineData(Transport.Postgres, false)]
    [InlineData(Transport.Postgres, true)]
    public async Task WaitUntilIdleAsync_Should_Return_When_TheRelayIsHeardBeforeTheCommit(
        Transport transport,
        bool saveWithoutTransaction)
    {
        // arrange
        var gate = new CommitAfterAcknowledgementGate();
        await using var host = await StartAsync(transport, HandleOrders, aheadOfHarness: gate);
        gate.Host = host;

        // act
        if (saveWithoutTransaction)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var (db, bus) = Resolve(scope);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            await db.SaveChangesAsync(TestToken);
        }
        else
        {
            await PublishInTransactionAsync(host, new OrderPlaced(1));
        }

        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Equal(
            [MessageDeliveryKind.Acknowledged, MessageDeliveryKind.OutboxCommitted],
            host.Events.Kinds.Where(
                k => k is MessageDeliveryKind.Acknowledged
                    or MessageDeliveryKind.OutboxCommitted));
        Assert.Single(host.Harness.Published<OrderPlaced>());
        Assert.Single(host.Harness.Consumed<OrderPlaced>());
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task WaitUntilIdleAsync_Should_CoverTheRelayReport_When_ItComesAfterTheConsumer(
        Transport transport)
    {
        // arrange
        var gate = new HoldRelayedGate();
        await using var host = await StartAsync(transport, HandleOrders, aheadOfHarness: gate);
        await PublishInTransactionAsync(host, new OrderPlaced(1));
        await host.Events.SeenAsync(MessageDeliveryKind.Acknowledged, TestToken);

        // act
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);
        var completedBeforeTheReport = wait.IsCompleted;
        gate.Release();
        await wait;

        // assert
        Assert.False(completedBeforeTheReport);
        Assert.Single(host.Harness.Published<OrderPlaced>());
        Assert.Single(host.Harness.Consumed<OrderPlaced>());
    }

    [Theory]
    [InlineData(Transport.InMemory)]
    [InlineData(Transport.Postgres)]
    public async Task ResetAsync_Should_RemoveTheRows_When_TheyAreNotSent(Transport transport)
    {
        // arrange
        await using var host = await StartAsync(
            transport,
            bus =>
            {
                HandleOrders(bus);
                bus.AddEventHandler<OrderShippedHandler>();
            });
        // One committed row whose send fails, and one whose outcome is unknown.
        FailDispatches(host, attempts: int.MaxValue);
        await PublishInTransactionAsync(host, new OrderPlaced(1));
        await host.Events.SeenAsync(MessageDeliveryKind.OutboxRelayFailed, TestToken);
        await using var connection = new NpgsqlConnection(host.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var transaction = await connection.BeginTransactionAsync(TestToken);
        await PublishAsync(host, connection, transaction, new OrderPlaced(2));
        await transaction.CommitAsync(TestToken);
        var unknown = await Record.ExceptionAsync(
            () => host.Harness.WaitUntilIdleAsync(TestToken));
        var before = await MessageRows.CountOutboxAsync(host.ConnectionString, TestToken);

        // act
        await host.Harness.ResetAsync(TestToken);

        // assert
        var after = await MessageRows.CountOutboxAsync(host.ConnectionString, TestToken);
        Assert.IsType<MessageBusTestHarnessException>(unknown);
        Assert.Equal((2L, 0L), (before, after));
        // The sends of this message do not fail.
        await PublishInTransactionAsync(host, new OrderShipped(3));
        await host.Harness.WaitUntilIdleAsync(TestToken);
        host.Harness.Verify();
        Assert.Equal([new OrderShipped(3)], host.Harness.Published().Select(p => p.Message));
        Assert.Equal([new OrderShipped(3)], host.Harness.Consumed().Select(c => c.Message));
    }

    private async Task<Host> StartAsync(
        Transport transport,
        Action<IMessageBusHostBuilder> configure,
        bool useOutbox = true,
        IMessagingDiagnosticEventListener? aheadOfHarness = null)
    {
        var connectionString = await fixture.CreateDatabaseAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<TestDbContext>(o => o.UseTestNpgsql(connectionString));
        var events = new SeenEvents();
        if (aheadOfHarness is not null)
        {
            services.AddMessageBus().AddDiagnosticEventListener(aheadOfHarness);
        }

        var bus = services.AddMessageBusTestHarness().AddMessageBus();
        // Behind the listener of the harness: when it sees an event, the harness has recorded it.
        bus.AddDiagnosticEventListener(events);
        bus.AddEntityFramework<TestDbContext>(
            ef =>
            {
                if (useOutbox)
                {
                    ef.UsePostgresOutbox();
                }

                ef.UseTransaction();
            });
        configure(bus);

        if (transport == Transport.Postgres)
        {
            bus.AddPostgres(t => t.ConnectionString(connectionString));
        }
        else
        {
            bus.AddInMemory();
        }

        var provider = services.BuildServiceProvider(validateScopes: true);
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            await db.Database.EnsureCreatedAsync(TestToken);
        }

        var host = new Host(provider, events, connectionString);
        await host.Harness.StartAsync(TestToken);
        return host;
    }

    private static void HandleOrders(IMessageBusHostBuilder bus)
    {
        bus.Services.AddSingleton(new Gate());
        bus.AddEventHandler<OrderPlacedHandler>();
    }

    private static Action<IMessageBusHostBuilder> HandleOrdersOn(TimeProvider clock)
        => bus =>
        {
            bus.Services.AddSingleton(clock);
            HandleOrders(bus);
        };

    private static (TestDbContext Db, IMessageBus Bus) Resolve(AsyncServiceScope scope)
        => (
            scope.ServiceProvider.GetRequiredService<TestDbContext>(),
            scope.ServiceProvider.GetRequiredService<IMessageBus>());

    private static async Task PublishInTransactionAsync<T>(Host host, T message)
        where T : notnull
    {
        await using var scope = host.Services.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await bus.PublishAsync(message, TestToken);
        await transaction.CommitAsync(TestToken);
    }

    // The context is gone while the transaction of the application is still open.
    private static async Task PublishAsync(
        Host host,
        DbConnection connection,
        DbTransaction transaction,
        OrderPlaced message)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        db.Database.SetDbConnection(connection);
        await db.Database.UseTransactionAsync(transaction, TestToken);
        await bus.PublishAsync(message, TestToken);
    }

    private static void FailDispatches(Host host, int attempts)
    {
        var dispatch = new ScriptedDispatch(
            attempt => attempt.Number <= attempts
                ? throw new InvalidOperationException("The broker is unreachable.")
                : attempt.SendAsync());
        dispatch.InterceptPublishEndpoint<OrderPlaced>(
            (MessagingRuntime)host.Services.GetRequiredService<IMessagingRuntime>());
    }

    // Fails the first send of all, whichever message it is.
    private static void FailFirstDispatch(Host host)
    {
        var sends = 0;
        var dispatch = new ScriptedDispatch(
            attempt => Interlocked.Increment(ref sends) == 1
                ? throw new InvalidOperationException("The broker is unreachable.")
                : attempt.SendAsync());
        dispatch.InterceptPublishEndpoint<OrderPlaced>(
            (MessagingRuntime)host.Services.GetRequiredService<IMessagingRuntime>());
    }

    // Ends the session that commits an outbox row, while it commits.
    private static async Task TerminateCommitsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestToken);
        await using var command = new NpgsqlCommand(
            """
            CREATE FUNCTION terminate_commit() RETURNS trigger AS $$
            BEGIN
                PERFORM pg_terminate_backend(pg_backend_pid());
                RETURN NULL;
            END $$ LANGUAGE plpgsql;
            CREATE CONSTRAINT TRIGGER terminate_at_commit AFTER INSERT ON outbox_messages
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION terminate_commit();
            """,
            connection);
        await command.ExecuteNonQueryAsync(TestToken);
    }

    private static string Unknown(string call, string reason)
        => $"{call} cannot tell whether the host is idle.\n"
            + "The transaction that published HarnessOutboxTests.OrderPlaced ended without a "
            + $"known outcome ({reason}).";

    public enum Transport
    {
        InMemory,
        Postgres
    }

    public enum Staging
    {
        BusInTransaction,
        ContextSavedInTransaction,
        ContextNeverSaved
    }

    public sealed record OrderPlaced(int Id);

    public sealed record OrderShipped(int Id);

    public sealed record ShipOrder(int Id);

    public sealed record ChargeCard(int Id) : IEventRequest<CardCharged>;

    public sealed record CardCharged(int Id);

    public sealed class Gate
    {
        public bool Holds { get; init; }

        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask EnterAsync(CancellationToken cancellationToken)
        {
            Entered.TrySetResult();

            if (Holds)
            {
                await Release.Task.WaitAsync(cancellationToken);
            }
        }
    }

    public sealed class OrderPlacedHandler(Gate gate) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
            => gate.EnterAsync(cancellationToken);
    }

    public sealed class ShippingHandler(IMessageBus bus) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
            => bus.PublishAsync(new OrderShipped(message.Id), cancellationToken);
    }

    public sealed class OrderShippedHandler(Gate gate) : IEventHandler<OrderShipped>
    {
        public ValueTask HandleAsync(OrderShipped message, CancellationToken cancellationToken)
            => gate.EnterAsync(cancellationToken);
    }

    public sealed class ShipOrderHandler : IEventRequestHandler<ShipOrder>
    {
        public ValueTask HandleAsync(ShipOrder request, CancellationToken cancellationToken)
            => default;
    }

    public sealed class ChargeCardHandler : IEventRequestHandler<ChargeCard, CardCharged>
    {
        public ValueTask<CardCharged> HandleAsync(
            ChargeCard request,
            CancellationToken cancellationToken)
            => new(new CardCharged(request.Id));
    }

    public sealed class RenamedOutboxDbContext(DbContextOptions<RenamedOutboxDbContext> options)
        : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.AddPostgresOutbox();
            var outbox = modelBuilder.Entity<OutboxMessage>().ToTable("relay_queue", "messaging");
            outbox.Property(m => m.Id).HasColumnName("message_id");
            outbox.Property(m => m.Envelope).HasColumnName("payload");
            outbox.Property(m => m.TimesSent).HasColumnName("attempts");
            outbox.Property(m => m.TransactionId).HasColumnName("unit_of_work");
        }
    }

    private sealed class SeenEvents : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly ConcurrentDictionary<MessageDeliveryKind, SemaphoreSlim> _seen = [];
        private readonly ConcurrentQueue<MessageDeliveryKind> _kinds = [];

        public IEnumerable<MessageDeliveryKind> Kinds => _kinds;

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            _kinds.Enqueue(delivery.Kind);
            Signal(delivery.Kind).Release();
        }

        public Task SeenAsync(MessageDeliveryKind kind, CancellationToken cancellationToken)
            => Signal(kind).WaitAsync(cancellationToken);

        public bool Wait(MessageDeliveryKind kind, TimeSpan timeout) => Signal(kind).Wait(timeout);

        private SemaphoreSlim Signal(MessageDeliveryKind kind)
            => _seen.GetOrAdd(kind, static _ => new SemaphoreSlim(0));
    }

    // Ahead of the listener of the harness, so the harness hears of the commit only after the wait.
    private sealed class CommitAfterAcknowledgementGate
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        public Host? Host { get; set; }

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.OutboxCommitted)
            {
                Host!.SignalRelay();
                // The bus only logs what a listener throws, so the test asserts the order.
                Host.Events.Wait(MessageDeliveryKind.Acknowledged, AcceptanceHost.Deadline);
            }
        }
    }

    // Ahead of the listener of the harness, so the harness hears of a relayed row once released.
    private sealed class HoldRelayedGate
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly TaskCompletionSource _released =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _released.TrySetResult();

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.OutboxRelayed)
            {
                // Only stops a broken test from blocking the relay for ever.
                _released.Task.Wait(AcceptanceHost.Deadline);
            }
        }
    }

    // Moves the clock while the failure of the relay is reported.
    private sealed class MoveClockAtRelayFailure(FakeTimeProvider clock, TimeSpan amount)
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        public DateTimeOffset? Due { get; private set; }

        public TaskCompletionSource Moved { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<DateTimeOffset> RelayedAt { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.OutboxRelayFailed)
            {
                Due = delivery.DueTime;
                clock.Advance(amount);
                Moved.TrySetResult();
            }
            else if (delivery.Kind == MessageDeliveryKind.OutboxRelayed)
            {
                RelayedAt.TrySetResult(clock.GetUtcNow());
            }
        }
    }

    private sealed class Host(
        ServiceProvider provider,
        SeenEvents events,
        string connectionString)
        : IAsyncDisposable
    {
        public IServiceProvider Services => provider;

        public SeenEvents Events => events;

        public string ConnectionString => connectionString;

        public MessageBusTestHarness Harness
            => provider.GetRequiredService<MessageBusTestHarness>();

        public void SignalRelay()
            => provider.GetRequiredKeyedService<IOutboxSignal>(typeof(TestDbContext)).Set();

        public ValueTask DisposeAsync() => provider.DisposeAsync();
    }
}
