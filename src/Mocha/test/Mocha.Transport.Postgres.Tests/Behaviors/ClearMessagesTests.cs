using System.Collections.Concurrent;
using System.Text.Json;
using System.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.Postgres.Tests.Helpers;
using Npgsql;
using static Mocha.MessageDeliveryKind;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public sealed class ClearMessagesTests(PostgresFixture fixture)
{
    private const string OrderQueue = "orders";
    private const string UnconsumedQueue = "audit";
    private const string CountMessagesSql = "SELECT COUNT(*) FROM mocha_message";

    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ClearMessagesAsync_Should_RemoveQueuedAndUnconsumedMessages_When_HandlerIsBusy()
    {
        // arrange
        await using var host = await StartAsync();
        await host.PublishAsync("block-busy");
        await host.Probe.WaitForHandledAsync(1);
        await host.PublishAsync("queued");
        await host.SendAsync("audited", UnconsumedQueue);

        // act
        await host.ClearAsync();
        var remaining = await host.CountAsync(CountMessagesSql);
        await host.PublishAsync("published");
        await host.Probe.WaitForHandledAsync(1);

        // assert
        Assert.Equal(0, remaining);
        Assert.Equal(["block-busy", "published"], host.Probe.Handled);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_RemoveScheduledAndParkedMessages_When_TheyAreNotYetDue()
    {
        // arrange
        await using var host = await StartAsync();
        await host.PublishAsync("fail-parked");
        await host.Deliveries.WaitAsync(Redelivered, 1, TestToken);
        await host.PublishAsync("scheduled", DateTimeOffset.UtcNow.AddHours(1));
        // The failed delivery is acknowledged once its parked copy is stored.
        await host.Deliveries.WaitAsync(Acknowledged, 1, TestToken);
        var waiting = await host.CountAsync(CountMessagesSql);

        // act
        await host.ClearAsync();

        // assert
        Assert.Equal(2, waiting);
        Assert.Equal(0, await host.CountAsync(CountMessagesSql));
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_RemoveRowsOnly_When_RowsAreInEveryState()
    {
        // arrange
        await using var host = await StartAsync();
        // ready, leased, scheduled, waiting for its back-off and at its delivery limit
        await host.ExecuteAsync(
            $"""
            INSERT INTO mocha_message
                (body, queue_id, consumer_id, scheduled_time, last_delivered, delivery_count)
            SELECT ''::bytea, q.id, s.consumer_id, s.scheduled_time, s.last_delivered, s.delivery_count
            FROM mocha_queue q
            CROSS JOIN (VALUES
                (NULL::uuid, NULL::timestamptz, NULL::timestamptz, 0),
                (gen_random_uuid(), NULL, now(), 1),
                (NULL, now() + INTERVAL '1 hour', NULL, 0),
                (NULL, NULL, now(), 3),
                (NULL, NULL, now(), 10)
            ) AS s (consumer_id, scheduled_time, last_delivered, delivery_count)
            WHERE q.name = '{UnconsumedQueue}'
            """);
        var rows = await host.CountAsync(CountMessagesSql);
        var tables = await host.ReadOtherTablesAsync();

        // act
        await host.ClearAsync();

        // assert
        Assert.Equal(5, rows);
        Assert.Equal(0, await host.CountAsync(CountMessagesSql));
        Assert.Equal(tables, await host.ReadOtherTablesAsync());
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_NotRunHandler_When_MessagesOfSeveralReadsRun()
    {
        // arrange
        await using var host = await StartAsync(maxConcurrency: 2);
        await host.PublishAsync("block-first");
        await host.Probe.WaitForHandledAsync(1);
        await host.PublishAsync("block-second");
        await host.Probe.WaitForHandledAsync(1);
        await host.PublishAsync("block-queued");

        // act
        await host.ClearAsync();
        var remaining = await host.CountAsync(CountMessagesSql);
        await host.PublishAsync("published");
        await host.Probe.WaitForHandledAsync(1);

        // assert
        Assert.Equal(0, remaining);
        Assert.Equal(["block-first", "block-second", "published"], host.Probe.Handled);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_WaitForTheMessageOfAnEarlierRead_When_LaterOnesEnded()
    {
        // arrange
        await using var host = await StartAsync(maxConcurrency: 2);
        await host.PublishAsync("ignore-busy");
        await host.Probe.WaitForHandledAsync(1);
        await host.PublishAsync("second");
        await host.Probe.WaitForHandledAsync(1);
        await host.PublishAsync("third");
        await host.Probe.WaitForHandledAsync(1);

        // act
        // Only the clear of the transport, so that no running delivery is cancelled or awaited.
        var clear = host.Transport.ClearMessagesAsync(TestToken).AsTask();
        var early = await Record.ExceptionAsync(
            () => clear.WaitAsync(TimeSpan.FromSeconds(1), TestToken));
        host.Probe.Release.SetResult();
        await clear.WaitAsync(s_timeout, TestToken);

        // assert
        Assert.IsType<TimeoutException>(early);
        Assert.Equal(0, await host.CountAsync(CountMessagesSql));
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_RemoveCopy_When_CancelledHandlerPublishesBeforeItEnds()
    {
        // arrange
        await using var host = await StartAsync();
        await host.PublishAsync("republish");
        await host.Probe.WaitForHandledAsync(1);

        // act
        await host.ClearAsync();
        var remaining = await host.CountAsync(CountMessagesSql);
        await host.PublishAsync("published");
        await host.Probe.WaitForHandledAsync(1);

        // assert
        Assert.Equal(0, remaining);
        Assert.Equal(["republish", "published"], host.Probe.Handled);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_KeepTheBusWorking_When_ItReturned()
    {
        // arrange
        await using var host = await StartAsync();
        await host.PublishAsync("block-busy");
        await host.Probe.WaitForHandledAsync(1);
        var runtime = host.Services.GetRequiredService<IMessagingRuntime>();
        var description = JsonSerializer.Serialize(runtime.Description);

        // act
        await host.ClearAsync();
        var cleared = JsonSerializer.Serialize(runtime.Description);
        await host.PublishAsync("published");
        await host.PublishAsync("scheduled", DateTimeOffset.UtcNow.AddSeconds(1));
        await host.Probe.WaitForHandledAsync(2);
        var response = await host.RequestAsync("requested", TestToken);

        // assert
        Assert.Equal(description, cleared);
        Assert.Equal("requested", response.OrderId);
        Assert.Equal(["block-busy", "published", "scheduled"], host.Probe.Handled.Order());
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_NotCancelTheCaller_When_RequestWaitsForReply()
    {
        // arrange
        await using var host = await StartAsync();
        using var caller = new CancellationTokenSource();
        var request = host.RequestAsync("block-request", caller.Token);
        await host.Probe.WaitForHandledAsync(1);

        // act
        await host.ClearAsync();
        var waiting = !request.IsCompleted;
        await caller.CancelAsync();

        // assert
        Assert.True(waiting);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => request.WaitAsync(s_timeout, TestToken));
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_KeepMessages_When_TheyWaitInQueuesOfAnotherHost()
    {
        // arrange
        await using var host = await StartAsync();
        var invoices = new InvoiceProbe();
        await using var other = await StartInvoiceHostAsync(host.ConnectionString, invoices);
        await PublishInvoiceAsync(other.Provider, 1);
        await invoices.WaitForHandledAsync();
        await PublishInvoiceAsync(other.Provider, 2);

        // act
        await host.ClearAsync();
        invoices.Release.SetResult();
        await invoices.WaitForHandledAsync();

        // assert
        Assert.Equal([1, 2], invoices.Handled);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_ReportDiscarded_When_ItDeletesARow()
    {
        // arrange
        await using var host = await StartAsync();
        await host.PublishAsync("block-busy");
        await host.Probe.WaitForHandledAsync(1);
        await host.PublishAsync("queued");
        // The endpoint can read on as soon as the running message ends, which can be before the
        // clear reaches its queue. The back-off keeps the waiting message there.
        await host.ExecuteAsync(
            """
            UPDATE mocha_message SET delivery_count = 9, last_delivered = now()
            WHERE consumer_id IS NULL
            """);
        await host.PublishAsync("scheduled", DateTimeOffset.UtcNow.AddHours(1));
        await host.SendAsync("audited", UnconsumedQueue);

        // act
        await host.ClearAsync();

        // assert
        // The running delivery deletes its own row and acknowledges it.
        var settled = host.Deliveries.Of(Acknowledged).Select(fact => fact.DeliveryId).ToHashSet();
        var deleted = host.Deliveries
            .Of(Enqueued)
            .Where(fact => !settled.Contains(fact.DeliveryId))
            .Select(fact => (fact.DeliveryId, fact.Queue, fact.Broker))
            .Order()
            .ToArray();
        Assert.Equal(3, deleted.Length);
        Assert.Equal(
            deleted,
            host.Deliveries
                .Of(Discarded)
                .Select(fact => (fact.DeliveryId, fact.Queue, fact.Broker))
                .Order());
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_HandleEveryLaterPublish_When_CalledAgainAndAgain()
    {
        // arrange
        await using var host = await StartAsync();
        var published = Enumerable.Range(0, 20).Select(i => $"published-{i}").ToArray();

        // act
        foreach (var orderId in published)
        {
            await host.ClearAsync();
            await host.PublishAsync(orderId);
            await host.Probe.WaitForHandledAsync(1);
        }

        // assert
        Assert.Equal(published, host.Probe.Handled);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_DiscardTheMovedCopy_When_ExhaustedMessageIsBeingMoved()
    {
        // arrange
        await using var host = await StartAsync();
        host.Move.Hold();
        var id = Guid.NewGuid();
        await host.ExecuteAsync(
            $"""
            INSERT INTO mocha_message (transport_message_id, body, queue_id, delivery_count)
            SELECT '{id}', ''::bytea, q.id, 10 FROM mocha_queue q WHERE q.name = '{OrderQueue}';
            SELECT pg_notify('mocha_queue_changed', '{OrderQueue}');
            """);
        await host.Move.Entered.Task.WaitAsync(s_timeout, TestToken);
        // Nothing but the gate shows that the endpoint is still busy with the moved message.
        var free = host.Endpoint(OrderQueue).QueueGate.CurrentCount;

        // act
        var clear = host.ClearAsync();
        host.Move.Open();
        await clear;

        // assert
        Assert.Equal(0, free);
        Assert.Equal(
            [Enqueued, DeadLettered, Acknowledged, Discarded],
            host.Deliveries
                .Facts
                .Where(fact => fact.DeliveryId == id.ToString("D"))
                .Select(fact => fact.Kind));
        Assert.Equal(0, await host.CountAsync(CountMessagesSql));
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_ReleaseTheEndpoints_When_CancelledWhileItWaitsForOne()
    {
        // arrange
        await using var host = await StartAsync();
        await host.SendAsync("audited", UnconsumedQueue);
        var endpoints = host.Transport.ReceiveEndpoints.Cast<PostgresReceiveEndpoint>().ToArray();
        // The last one, so that the call holds all the others when it starts to wait.
        await endpoints[^1].QueueGate.WaitAsync(TestToken);
        using var cancellation = new CancellationTokenSource();
        var clear = host.Transport.ClearMessagesAsync(cancellation.Token).AsTask();

        // act
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => clear.WaitAsync(s_timeout, TestToken));
        endpoints[^1].QueueGate.Release();
        await host.PublishAsync("published");
        await host.Probe.WaitForHandledAsync(1);

        // assert
        Assert.Equal(1, await host.CountAsync($"{CountMessagesSql} WHERE consumer_id IS NULL"));
        Assert.Empty(host.Deliveries.Of(Discarded));
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_ReleaseTheEndpoints_When_CancelledWhileAMessageRuns()
    {
        // arrange
        await using var host = await StartAsync(maxConcurrency: 2);
        await host.PublishAsync("ignore-busy");
        await host.Probe.WaitForHandledAsync(1);
        using var cancellation = new CancellationTokenSource();
        var clear = host.Transport.ClearMessagesAsync(cancellation.Token).AsTask();

        // act
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => clear.WaitAsync(s_timeout, TestToken));
        await host.PublishAsync("published");
        await host.Probe.WaitForHandledAsync(1);
        host.Probe.Release.SetResult();

        // assert
        Assert.Equal(["ignore-busy", "published"], host.Probe.Handled);
        Assert.Empty(host.Deliveries.Of(Discarded));
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_DeleteTheRows_When_CallerRollsBackItsTransactionScope()
    {
        // arrange
        await using var host = await StartAsync();
        await host.SendAsync("audited", UnconsumedQueue);
        var rows = await host.CountAsync(CountMessagesSql);

        // act
        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await host.ClearAsync();
        }

        // assert
        Assert.Equal(1, rows);
        Assert.Equal(0, await host.CountAsync(CountMessagesSql));
    }

    [Fact]
    public async Task StopAsync_Should_Complete_When_ClearWaitsForHandlerThatIgnoresItsToken()
    {
        // arrange
        await using var host = await StartAsync();
        var clear = await host.ClearWhileHandlerIgnoresItsTokenAsync();
        var runtime = (MessagingRuntime)host.Services.GetRequiredService<IMessagingRuntime>();
        var waiting = !clear.IsCompleted;

        // act
        var stop = runtime.StopAsync(TestToken).AsTask();
        host.Probe.Release.SetResult();
        await stop.WaitAsync(s_timeout, TestToken);
        await clear.WaitAsync(s_timeout, TestToken);

        // assert
        Assert.True(waiting);
        Assert.Equal(0, await host.CountAsync(CountMessagesSql));
    }

    [Fact]
    public async Task DisposeAsync_Should_Complete_When_ClearWaitsForHandlerThatIgnoresItsToken()
    {
        // arrange
        await using var host = await StartAsync();
        var clear = await host.ClearWhileHandlerIgnoresItsTokenAsync();
        var waiting = !clear.IsCompleted;

        // act
        var disposal = ((ServiceProvider)host.Services).DisposeAsync().AsTask();
        host.Probe.Release.SetResult();
        await disposal.WaitAsync(s_timeout, TestToken);
        // The disposal closes the connections of the transport, so the clear can end with an error.
        await Record.ExceptionAsync(() => clear.WaitAsync(s_timeout, TestToken));

        // assert
        Assert.True(waiting);
        Assert.True(clear.IsCompleted);
    }

    private async Task<Host> StartAsync(int maxConcurrency = 1)
    {
        var database = await fixture.CreateDatabaseAsync($"clear_{Guid.NewGuid():N}");
        var probe = new Probe();
        var deliveries = new DeliveryRecorder();
        var move = new MoveGate();
        var services = new ServiceCollection()
            .AddSingleton(probe)
            .AddSingleton<IMessagingDiagnosticEventListener>(deliveries)
            .AddSingleton<IMessagingDiagnosticEventListener>(move);
        var builder = services.AddMessageBus();
        builder
            .AddResilience(p => p
                .On<InvalidOperationException>()
                .Redeliver([TimeSpan.FromHours(1)]))
            .AddEventHandler<OrderHandler>()
            .AddRequestHandler<StatusHandler>();
        builder.AddPostgres(t =>
        {
            t.ConnectionString(database.ConnectionString);
            t.Endpoint(OrderQueue).Handler<OrderHandler>().MaxConcurrency(maxConcurrency);
            t.DeclareQueue(UnconsumedQueue);
        });

        return new Host(database, await builder.BuildTestBusAsync(), probe, deliveries, move);
    }

    private static async Task<TestBus> StartInvoiceHostAsync(
        string connectionString,
        InvoiceProbe probe)
    {
        var services = new ServiceCollection().AddSingleton(probe);
        var builder = services.AddMessageBus();
        builder.AddEventHandler<InvoiceHandler>();
        builder.AddPostgres(t =>
        {
            t.ConnectionString(connectionString);
            // A batch of one leaves the second message in the database while the first one runs.
            t.Endpoint("invoices").Handler<InvoiceHandler>().MaxConcurrency(1).MaxBatchSize(1);
        });

        return await builder.BuildTestBusAsync();
    }

    private static async Task PublishInvoiceAsync(IServiceProvider provider, int number)
    {
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider
            .GetRequiredService<IMessageBus>()
            .PublishAsync(new InvoiceRaised(number), TestToken);
    }

    private sealed class Host(
        DatabaseContext database,
        TestBus bus,
        Probe probe,
        DeliveryRecorder deliveries,
        MoveGate move) : IAsyncDisposable
    {
        public string ConnectionString => database.ConnectionString;

        public IServiceProvider Services => bus.Provider;

        public PostgresMessagingTransport Transport => bus.Transport;

        public Probe Probe => probe;

        public DeliveryRecorder Deliveries => deliveries;

        public MoveGate Move => move;

        public PostgresReceiveEndpoint Endpoint(string name)
            => bus.Transport.ReceiveEndpoints
                .OfType<PostgresReceiveEndpoint>()
                .Single(e => e.Name == name);

        public Task ClearAsync()
            => Services
                .GetRequiredService<IMessagingRuntime>()
                .ClearMessagesAsync(TestToken)
                .AsTask()
                .WaitAsync(s_timeout, TestToken);

        /// <summary>
        /// Starts to clear the transport while a handler runs that ends only once
        /// <see cref="Probe.Release"/> is set. The clear waits for that handler.
        /// </summary>
        public async Task<Task> ClearWhileHandlerIgnoresItsTokenAsync()
        {
            await PublishAsync("ignore-busy");
            await Probe.WaitForHandledAsync(1);
            await SendAsync("audited", UnconsumedQueue);

            return Transport.ClearMessagesAsync(TestToken).AsTask();
        }

        public async Task PublishAsync(string orderId, DateTimeOffset? scheduledTime = null)
        {
            await using var scope = Services.CreateAsyncScope();
            await scope.ServiceProvider
                .GetRequiredService<IMessageBus>()
                .PublishAsync(
                    new OrderCreated { OrderId = orderId },
                    new PublishOptions { ScheduledTime = scheduledTime },
                    TestToken);
        }

        public async Task SendAsync(string orderId, string queueName)
        {
            await using var scope = Services.CreateAsyncScope();
            await scope.ServiceProvider
                .GetRequiredService<IMessageBus>()
                .SendAsync(
                    new OrderCreated { OrderId = orderId },
                    new SendOptions { Endpoint = new Uri("queue:" + queueName) },
                    TestToken);
        }

        public async Task<OrderStatusResponse> RequestAsync(
            string orderId,
            CancellationToken cancellationToken)
        {
            using var linked =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, TestToken);
            await using var scope = Services.CreateAsyncScope();
            return await scope.ServiceProvider
                .GetRequiredService<IMessageBus>()
                .RequestAsync(new GetOrderStatus { OrderId = orderId }, linked.Token);
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(TestToken);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(TestToken);
        }

        public async Task<long> CountAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(TestToken);
            await using var command = new NpgsqlCommand(sql, connection);
            return (long)(await command.ExecuteScalarAsync(TestToken))!;
        }

        /// <summary>
        /// Returns the rows of every table of the transport but the messages, without the time of
        /// the last heartbeat.
        /// </summary>
        public async Task<string[]> ReadOtherTablesAsync()
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync(TestToken);
            var tables = new List<string>();

            await using (var command = new NpgsqlCommand(
                """
                SELECT tablename::text FROM pg_tables
                WHERE tablename LIKE 'mocha\_%' AND tablename <> 'mocha_message'
                ORDER BY tablename
                """,
                connection))
            await using (var reader = await command.ExecuteReaderAsync(TestToken))
            {
                while (await reader.ReadAsync(TestToken))
                {
                    tables.Add(reader.GetString(0));
                }
            }

            var rows = new List<string>();

            foreach (var table in tables)
            {
                await using var command = new NpgsqlCommand(
                    $"SELECT (to_jsonb(t) - 'updated_at')::text FROM {table} t ORDER BY 1",
                    connection);
                await using var reader = await command.ExecuteReaderAsync(TestToken);

                while (await reader.ReadAsync(TestToken))
                {
                    rows.Add($"{table} {reader.GetString(0)}");
                }
            }

            return [.. rows];
        }

        public async ValueTask DisposeAsync()
        {
            move.Open();
            await bus.DisposeAsync();
            await database.DisposeAsync();
        }
    }

    public sealed class Probe
    {
        private readonly SemaphoreSlim _handled = new(0);
        private readonly ConcurrentQueue<string> _orders = new();

        public IEnumerable<string> Handled => _orders;

        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Record(string orderId)
        {
            _orders.Enqueue(orderId);
            _handled.Release();
        }

        public async Task WaitForHandledAsync(int count)
        {
            for (var i = 0; i < count; i++)
            {
                Assert.True(await _handled.WaitAsync(s_timeout, TestToken));
            }
        }
    }

    public sealed class OrderHandler(Probe probe, IMessageBus bus) : IEventHandler<OrderCreated>
    {
        public async ValueTask HandleAsync(
            OrderCreated message,
            CancellationToken cancellationToken)
        {
            probe.Record(message.OrderId);

            if (message.OrderId.StartsWith("block", StringComparison.Ordinal))
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            if (message.OrderId.StartsWith("ignore", StringComparison.Ordinal))
            {
                await probe.Release.Task;
            }

            if (message.OrderId == "republish")
            {
                await Task
                    .Delay(Timeout.InfiniteTimeSpan, cancellationToken)
                    .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                await bus.PublishAsync(
                    new OrderCreated { OrderId = "copy" },
                    CancellationToken.None);
            }

            if (message.OrderId.StartsWith("fail", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("handler failed");
            }
        }
    }

    public sealed class StatusHandler(Probe probe)
        : IEventRequestHandler<GetOrderStatus, OrderStatusResponse>
    {
        public async ValueTask<OrderStatusResponse> HandleAsync(
            GetOrderStatus request,
            CancellationToken cancellationToken)
        {
            if (request.OrderId.StartsWith("block", StringComparison.Ordinal))
            {
                probe.Record(request.OrderId);
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return new OrderStatusResponse { OrderId = request.OrderId, Status = "shipped" };
        }
    }

    public sealed record InvoiceRaised(int Number);

    public sealed class InvoiceProbe
    {
        private readonly SemaphoreSlim _handled = new(0);
        private readonly ConcurrentQueue<int> _invoices = new();

        public IEnumerable<int> Handled => _invoices;

        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Record(int number)
        {
            _invoices.Enqueue(number);
            _handled.Release();
        }

        public async Task WaitForHandledAsync()
            => Assert.True(await _handled.WaitAsync(s_timeout, TestToken));
    }

    public sealed class InvoiceHandler(InvoiceProbe probe) : IEventHandler<InvoiceRaised>
    {
        public async ValueTask HandleAsync(
            InvoiceRaised message,
            CancellationToken cancellationToken)
        {
            probe.Record(message.Number);
            await probe.Release.Task.WaitAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Holds an endpoint while it reports a message that it moved to its error queue.
    /// </summary>
    private sealed class MoveGate : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly ManualResetEventSlim _open = new(initialState: true);

        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == DeadLettered && !_open.IsSet)
            {
                Entered.TrySetResult();
                _open.Wait(s_timeout);
            }
        }

        public void Hold() => _open.Reset();

        public void Open() => _open.Set();
    }
}
