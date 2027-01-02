using System.Collections.Concurrent;
using System.Text.Json;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Inbox;
using Mocha.Middlewares;
using Mocha.Outbox;
using Mocha.Sagas.EfCore;
using Mocha.Scheduling;
using Mocha.TestHelpers;
using Mocha.Transport.InMemory;
using Npgsql;
using static Mocha.EntityFrameworkCore.Postgres.Tests.PostgresMultipleContextOutboxTests;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class PostgresPendingMessageStoreTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    // Makes the server tell a session that it waits for a lock, once it waited for 1.5 seconds.
    private const string LockWaitOptions =
        "-c log_lock_waits=on -c client_min_messages=log -c deadlock_timeout=1500";

    private const string CountsSql =
        """
        SELECT format(
            'outbox=%s,scheduled=%s,saga=%s,inbox=%s',
            (SELECT COUNT(*) FROM outbox_messages),
            (SELECT COUNT(*) FROM scheduled_messages),
            (SELECT COUNT(*) FROM saga_states),
            (SELECT COUNT(*) FROM inbox_messages))
        """;

    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ClearMessagesAsync_Should_EmptyOnlyTheOutbox_When_RowsAreInEveryState()
    {
        // arrange
        await using var host = await StartAsync();
        await InsertRowsInEveryStateAsync(host);
        await InsertSagaAndInboxRowAsync(host);
        var before = await host.ReadCountsAsync();

        // act
        await host.ClearAsync(TestToken);

        // assert
        Assert.Equal("outbox=9,scheduled=0,saga=1,inbox=1", before);
        Assert.Equal("outbox=0,scheduled=0,saga=1,inbox=1", await host.ReadCountsAsync());
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_EmptyTheScheduler_When_MessagesAreDueLaterOrFailed()
    {
        // arrange
        await using var host = await StartAsync();
        await InsertScheduledRowsAsync(host);
        var before = await host.ReadCountsAsync();

        // act
        await host.ClearAsync(TestToken);

        // assert
        Assert.Equal("outbox=0,scheduled=2,saga=0,inbox=0", before);
        Assert.Equal("outbox=0,scheduled=0,saga=0,inbox=0", await host.ReadCountsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClearMessagesAsync_Should_WaitAndEmptyTheOutbox_When_RelayIsSending(
        bool sendFails)
    {
        // arrange
        await using var host = await StartAsync();
        var send = new HeldSend(host, "first", sendFails);
        await host.InsertTransactionAsync(
            host.Envelope("first"),
            host.Envelope("second"),
            host.Envelope("third"));
        await host.StartWorkersAsync();
        await send.WaitUntilEnteredAsync();

        // act
        var clear = host.ClearAsync(TestToken);
        await host.WaitUntilDeleteIsBlockedAsync(clear);
        send.Release();
        await clear;
        var counts = await host.ReadCountsAsync();
        await host.PublishThroughOutboxAsync("marker");
        await host.Probe.WaitForHandledAsync();

        // assert
        Assert.Equal("outbox=0,scheduled=0,saga=0,inbox=0", counts);
        Assert.Equal(["marker"], host.Probe.Handled);
        // A relay that PostgreSQL ends to break a deadlock only logs the error.
        Assert.Empty(host.DatabaseErrors());
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_KeepTheRows_When_CancelledWhileRelayIsSending()
    {
        // arrange
        await using var host = await StartAsync();
        var send = new HeldSend(host, "first", sendFails: false);
        await host.InsertTransactionAsync(host.Envelope("first"), host.Envelope("second"));
        await host.StartWorkersAsync();
        await send.WaitUntilEnteredAsync();
        using var cancellation = new CancellationTokenSource();
        var clear = host.ClearAsync(cancellation.Token);
        await host.WaitUntilDeleteIsBlockedAsync(clear);

        // act
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => clear);
        var counts = await host.ReadCountsAsync();
        send.Release();

        // assert
        Assert.Equal("outbox=2,scheduled=0,saga=0,inbox=0", counts);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_WaitPastTheCommandTimeout_When_RelayIsSending()
    {
        // arrange
        await using var host = await StartAsync(commandTimeout: 1);
        var send = new HeldSend(host, "first", sendFails: false);
        await host.InsertTransactionAsync(host.Envelope("first"), host.Envelope("second"));
        await host.StartWorkersAsync();
        await send.WaitUntilEnteredAsync();

        // act
        var clear = host.ClearAsync(TestToken);
        // The server reports the wait only after the command timeout has passed.
        await host.WaitUntilDeleteIsBlockedAsync(clear);
        send.Release();
        await clear;

        // assert
        Assert.Equal("outbox=0,scheduled=0,saga=0,inbox=0", await host.ReadCountsAsync());
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_EmptyBothTables_When_RelaySchedulesARowDuringTheCall()
    {
        // arrange
        await using var host = await StartAsync();
        var send = new HeldSend(host, "first", sendFails: false);
        await host.InsertTransactionAsync(
            host.Envelope("first"),
            host.Envelope("later", DateTimeOffset.UtcNow.AddHours(1)));
        await host.StartWorkersAsync();
        await send.WaitUntilEnteredAsync();

        // act
        var clear = host.ClearAsync(TestToken);
        await host.WaitUntilDeleteIsBlockedAsync(clear);
        send.Release();
        await clear;

        // assert
        Assert.Single(host.Deliveries.Of(MessageDeliveryKind.Scheduled));
        Assert.Equal("outbox=0,scheduled=0,saga=0,inbox=0", await host.ReadCountsAsync());
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_DeleteTheRows_When_CallerRollsBackItsTransactionScope()
    {
        // arrange
        await using var host = await StartAsync();
        await MessageRows.InsertOutboxAsync(
            host.ConnectionString, host.Envelope("unsent"), TestToken);
        await InsertScheduledRowsAsync(host);

        // act
        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await host.ClearAsync(TestToken);
        }

        // assert
        Assert.Equal("outbox=0,scheduled=0,saga=0,inbox=0", await host.ReadCountsAsync());
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_EmptyEveryOutbox_When_HostHasTwoContexts()
    {
        // arrange
        var firstConnection = await fixture.CreateDatabaseAsync();
        var secondConnection = await fixture.CreateDatabaseAsync();
        await using var provider = CreateTwoContextProvider(
            firstConnection,
            secondConnection,
            ef => ef.UsePostgresOutbox());
        await using (var scope = provider.CreateAsyncScope())
        {
            var first = scope.ServiceProvider.GetRequiredService<FirstDbContext>();
            var second = scope.ServiceProvider.GetRequiredService<SecondDbContext>();
            await first.Database.EnsureCreatedAsync(TestToken);
            await second.Database.EnsureCreatedAsync(TestToken);
        }

        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(TestToken);
        var envelope = new MessageEnvelope { MessageId = "unsent" };
        await MessageRows.InsertOutboxAsync(firstConnection, envelope, TestToken);
        await MessageRows.InsertOutboxAsync(secondConnection, envelope, TestToken);

        // act
        await runtime.ClearMessagesAsync(TestToken);

        // assert
        Assert.Equal(0, await MessageRows.CountOutboxAsync(firstConnection, TestToken));
        Assert.Equal(0, await MessageRows.CountOutboxAsync(secondConnection, TestToken));
    }

    [Fact]
    public async Task UsePostgresOutbox_Should_RegisterOneStorePerContext_When_CalledTwice()
    {
        // arrange
        await using var provider = CreateTwoContextProvider(
            "Host=localhost;Database=first",
            "Host=localhost;Database=second",
            ef =>
            {
                ef.UsePostgresOutbox();
                ef.UsePostgresOutbox();
                ef.UsePostgresScheduling();
                ef.UsePostgresScheduling();
            });
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();

        // act
        var stores = provider.GetServices<IPendingMessageStore>();

        // assert
        Assert.Equal([0, 0, 100, 100], stores.Select(store => store.Order).Order());
        // The runtime reads its own services too, so a store there would be cleared twice.
        Assert.Empty(runtime.Services.GetServices<IPendingMessageStore>());
    }

    private static ServiceProvider CreateTwoContextProvider(
        string firstConnection,
        string secondConnection,
        Action<IEntityFrameworkCoreBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<FirstDbContext>(o => o.UseTestNpgsql(firstConnection));
        services.AddDbContext<SecondDbContext>(o => o.UseTestNpgsql(secondConnection));
        var builder = services.AddMessageBus();
        builder.AddEntityFramework<FirstDbContext>(configure);
        builder.AddEntityFramework<SecondDbContext>(configure);
        builder.AddInMemory();

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private async Task<Host> StartAsync(int commandTimeout = 30)
    {
        var connectionString = await fixture.CreateDatabaseAsync();
        var schema = new DbContextOptionsBuilder<TestDbContext>().UseTestNpgsql(connectionString);
        await using (var context = new TestDbContext(schema.Options))
        {
            await context.Database.EnsureCreatedAsync(TestToken);
        }

        var hostConnectionString = new NpgsqlConnectionStringBuilder(connectionString)
        {
            CommandTimeout = commandTimeout,
            Options = LockWaitOptions
        }.ConnectionString;
        var deleteIsBlocked =
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logs = FakeLogging.CreateProvider<PostgresOutboxProcessor>();
        var deliveries = new DeliveryRecorder();
        var probe = new Probe();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(logs));
        services.AddSingleton(probe);
        services.AddSingleton<IMessagingDiagnosticEventListener>(deliveries);
        services.AddDbContext<TestDbContext>(o => o.UseTestNpgsql(hostConnectionString));
        var builder = services.AddMessageBus();
        builder.AddEntityFramework<TestDbContext>(ef =>
        {
            // The relay looks once when it starts and then only when a commit signals it.
            ef.UsePostgresOutbox(o => o.PollingInterval = TimeSpan.FromMinutes(10));
            ef.UsePostgresScheduling();
        });
        builder.AddEventHandler<PendingEventHandler>();
        // Without its own scheduled message store, so that the stored scheduler takes over.
        builder.ConfigureMessageBus(
            bus => bus.AddTransport(new InMemoryMessagingTransport(static _ => { })));

        // Only the delete of the outbox can wait for a lock on these connections.
        services.PostConfigure<PostgresMessageOutboxOptions>(
            typeof(TestDbContext).FullName,
            options =>
            {
                var createConnection = options.CreateConnection;
                options.CreateConnection = scoped =>
                {
                    var connection = createConnection(scoped);
                    connection.Notice += (_, args) =>
                    {
                        var message = args.Notice.MessageText;

                        if (message.Contains("still waiting for", StringComparison.Ordinal))
                        {
                            deleteIsBlocked.TrySetResult();
                        }
                    };
                    return connection;
                };
            });

        var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true });

        var host = new Host(
            provider,
            connectionString,
            probe,
            deliveries,
            logs.Collector,
            deleteIsBlocked.Task);
        await host.StartRuntimeAsync();
        return host;
    }

    private static async Task InsertRowsInEveryStateAsync(Host host)
    {
        var connectionString = host.ConnectionString;

        await MessageRows.InsertOutboxAsync(connectionString, host.Envelope("new"), TestToken);
        await MessageRows.InsertOutboxAsync(
            connectionString,
            host.Envelope("failed"),
            transactionId: null,
            timesSent: 1,
            dueIn: TimeSpan.FromMinutes(10),
            TestToken);
        await MessageRows.InsertOutboxAsync(
            connectionString,
            host.Envelope("scheduled", DateTimeOffset.UtcNow.AddHours(1)),
            TestToken);
        await MessageRows.InsertOutboxAsync(connectionString, "[]", timesSent: 1, TestToken);
        await host.InsertTransactionAsync(
            host.Envelope("first"),
            host.Envelope("second"),
            host.Envelope("third"));

        // The second row with the ordering key waits for the first one.
        foreach (var messageId in new[] { "ordered", "waiting" })
        {
            await MessageRows.InsertOutboxAsync(
                connectionString,
                host.Envelope(messageId),
                OutboxMessageIdGenerator.Next(),
                Guid.NewGuid(),
                orderingKey: "key",
                TimeSpan.Zero,
                TestToken);
        }
    }

    private static async Task InsertScheduledRowsAsync(Host host)
    {
        await MessageRows.InsertScheduledAsync(
            host.ConnectionString, host.Envelope("due-later"), TestToken);
        var failed = await MessageRows.InsertScheduledAsync(
            host.ConnectionString, host.Envelope("failed"), TestToken);
        await host.ExecuteAsync(
            $$"""
            UPDATE scheduled_messages SET scheduled_time = NOW() + INTERVAL '1 hour';
            UPDATE scheduled_messages
            SET times_sent = 1, last_error = '{"message":"unreachable"}'
            WHERE id = '{{failed}}';
            """);
    }

    private static async Task InsertSagaAndInboxRowAsync(Host host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        var now = DateTimeOffset.UtcNow;
        context.Add(new SagaState(Guid.NewGuid(), "saga", JsonDocument.Parse("{}"), now, now));
        context.Add(new InboxMessage("handled", "consumer", "message", now));
        await context.SaveChangesAsync(TestToken);
    }

    public sealed record PendingEvent(string Name);

    public sealed class Probe
    {
        private readonly SemaphoreSlim _handled = new(0);
        private readonly ConcurrentQueue<string> _names = new();

        public IEnumerable<string> Handled => _names;

        public void Record(string name)
        {
            _names.Enqueue(name);
            _handled.Release();
        }

        public async Task WaitForHandledAsync()
            => Assert.True(await _handled.WaitAsync(s_timeout, TestToken));
    }

    public sealed class PendingEventHandler(Probe probe) : IEventHandler<PendingEvent>
    {
        public ValueTask HandleAsync(PendingEvent message, CancellationToken cancellationToken)
        {
            probe.Record(message.Name);
            return default;
        }
    }

    private sealed class Host(
        ServiceProvider provider,
        string connectionString,
        Probe probe,
        DeliveryRecorder deliveries,
        FakeLogCollector logs,
        Task deleteIsBlocked) : IAsyncDisposable
    {
        private readonly List<IHostedService> _workers = [];

        public IServiceProvider Services => provider;

        public string ConnectionString => connectionString;

        public Probe Probe => probe;

        public DeliveryRecorder Deliveries => deliveries;

        public MessagingRuntime Runtime
            => (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();

        public Task StartRuntimeAsync()
            => StartAsync(worker => worker is MessagingRuntimeHostedService);

        public Task StartWorkersAsync()
            => StartAsync(
                worker => worker is PostgresMessageBusOutboxWorker or ScheduledMessageWorker);

        public Task ClearAsync(CancellationToken cancellationToken)
            => Runtime
                .ClearMessagesAsync(cancellationToken)
                .AsTask()
                .WaitAsync(s_timeout, TestToken);

        public MessageEnvelope Envelope(string messageId, DateTimeOffset? scheduledTime = null)
        {
            var type = Runtime.GetMessageType(typeof(PendingEvent));

            return new MessageEnvelope
            {
                MessageId = messageId,
                MessageType = type.Identity,
                ContentType = MessageContentType.Json.Value,
                DestinationAddress = Runtime.GetPublishEndpoint(type).Address.ToString(),
                ScheduledTime = scheduledTime,
                Body = JsonSerializer.SerializeToUtf8Bytes(new PendingEvent(messageId))
            };
        }

        /// <summary>
        /// Inserts outbox rows of one transaction. The first envelope gets the smallest ID but the
        /// last place in the table, so only a delete that locks in ID order waits for it first.
        /// </summary>
        public async Task InsertTransactionAsync(params MessageEnvelope[] envelopes)
        {
            var transactionId = Guid.NewGuid();
            var rows = envelopes
                .Select(envelope => (Id: OutboxMessageIdGenerator.Next(), Envelope: envelope))
                .ToArray();

            foreach (var (id, envelope) in rows.Reverse())
            {
                await MessageRows.InsertOutboxAsync(
                    connectionString,
                    envelope,
                    id,
                    transactionId,
                    orderingKey: null,
                    TimeSpan.Zero,
                    TestToken);
            }
        }

        public async Task PublishThroughOutboxAsync(string name)
        {
            await using var scope = provider.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            await context.Outbox(bus).PublishAsync(new PendingEvent(name), TestToken);
            await context.SaveChangesAsync(TestToken);
        }

        public async Task WaitUntilDeleteIsBlockedAsync(Task clear)
        {
            // A clear that fails instead of waiting fails the test with its own error.
            var first = await Task.WhenAny(deleteIsBlocked, clear).WaitAsync(s_timeout, TestToken);
            await first;
            // A clear that ended without having waited fails the test.
            Assert.Same(deleteIsBlocked, first);
        }

        public async Task<string> ReadCountsAsync()
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(TestToken);
            await using var command = new NpgsqlCommand(CountsSql, connection);
            return (string)(await command.ExecuteScalarAsync(TestToken))!;
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(TestToken);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(TestToken);
        }

        public IEnumerable<PostgresException> DatabaseErrors()
            => logs.GetSnapshot().Select(record => record.Exception).OfType<PostgresException>();

        private async Task StartAsync(Func<IMessagingHostedService, bool> isSelected)
        {
            foreach (var worker in provider.GetMessagingHostedServices().Where(isSelected))
            {
                await worker.StartAsync(TestToken);
                _workers.Add(worker);
            }
        }

        public async ValueTask DisposeAsync()
        {
            for (var i = _workers.Count - 1; i >= 0; i--)
            {
                await _workers[i].StopAsync(CancellationToken.None);
            }

            await provider.DisposeAsync();
        }
    }

    /// <summary>
    /// Holds the send of one message until the test releases it.
    /// </summary>
    private sealed class HeldSend
    {
        private readonly TaskCompletionSource _entered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public HeldSend(Host host, string messageId, bool sendFails)
        {
            var dispatch = new ScriptedDispatch(async attempt =>
            {
                if (attempt.MessageId == messageId)
                {
                    _entered.TrySetResult();
                    await _release.Task;

                    if (sendFails)
                    {
                        throw new InvalidOperationException("The broker is unreachable.");
                    }
                }

                await attempt.SendAsync();
            });
            dispatch.InterceptPublishEndpoint<PendingEvent>(host.Runtime);
        }

        public Task WaitUntilEnteredAsync() => _entered.Task.WaitAsync(s_timeout, TestToken);

        public void Release() => _release.TrySetResult();
    }
}
