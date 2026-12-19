using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Middlewares;
using Mocha.Outbox;
using Mocha.Transport.InMemory;
using Npgsql;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class PostgresOutboxReaderTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string TypePrefix =
        "urn:message:mocha.entity-framework-core.postgres.tests:postgres-outbox-reader-tests.";

    [Fact]
    public async Task ReadOutboxMessagesAsync_Should_ReturnEventAndCommand_When_RelayIsStopped()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var host = await StartAsync<TestDbContext>(connectionString);
        var placed = new OrderPlaced(7, "book");
        var ship = new ShipOrder(7, "express");

        // act
        await using (var scope = host.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await bus.PublishAsync(
                placed,
                new PublishOptions { Headers = new() { ["tenant"] = "north" } },
                ct);
            await bus.SendAsync(
                ship,
                new SendOptions { Headers = new() { ["priority"] = "high" } },
                ct);
            await transaction.CommitAsync(ct);
        }

        var messages = await ReadAsync<TestDbContext>(host, ct);

        // assert
        Assert.Equal(
            [TypePrefix + "order-placed", TypePrefix + "ship-order"],
            messages.Select(m => m.Envelope.MessageType));
        Assert.Equal(
            [placed, ship],
            messages.Select(m => Deserialize(host, m)));
        Assert.Equal(
            [
                "memory://localhost/t/mocha.entity-framework-core.postgres.tests"
                + ".postgres-outbox-reader-tests.order-placed",
                "memory://localhost/q/postgres-outbox-reader-tests.ship-order"
            ],
            messages.Select(m => m.Envelope.DestinationAddress));
        Assert.Equal(
            ["message-kind=publish,tenant=north", "message-kind=send,priority=high"],
            messages.Select(m => Describe(m.Envelope.Headers)));
        Assert.Equal(
            [(0, true), (0, true)],
            messages.Select(m => (m.TimesSent,
                m.TransactionId.HasValue && m.TransactionId == messages[0].TransactionId)));
    }

    [Fact]
    public async Task ReadOutboxMessagesAsync_Should_ReturnNothing_When_OutboxIsEmpty()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var host = await StartAsync<TestDbContext>(connectionString);

        // act
        var messages = await ReadAsync<TestDbContext>(host, ct);

        // assert
        Assert.Empty(messages);
    }

    [Fact]
    public async Task ReadOutboxMessagesAsync_Should_ReturnNothing_When_RelayDispatchedTheMessage()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var host = await StartAsync<TestDbContext>(connectionString);
        var deliveries = host.GetRequiredService<Deliveries>();
        await PublishAsync<TestDbContext>(host, new OrderPlaced(7, "book"), ct);
        var pending = await ReadAsync<TestDbContext>(host, ct);

        // act
        var relay = host.GetServices<IHostedService>().OfType<PostgresMessageBusOutboxWorker>().Single();
        await relay.StartAsync(ct);
        OrderPlaced delivered;
        try
        {
            delivered = await deliveries.Placed.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
            await WaitForRelayTransactionAsync(connectionString, ct);
        }
        finally
        {
            await relay.StopAsync(CancellationToken.None);
        }

        var messages = await ReadAsync<TestDbContext>(host, ct);

        // assert
        Assert.Equal([new OrderPlaced(7, "book")], pending.Select(m => Deserialize(host, m)));
        Assert.Equal(new OrderPlaced(7, "book"), delivered);
        Assert.Empty(messages);
    }

    [Fact]
    public async Task ReadOutboxMessagesAsync_Should_ReadInTheOpenTransaction_When_MessageIsNotCommitted()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var host = await StartAsync<TestDbContext>(connectionString);
        await using var scope = host.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await bus.PublishAsync(new OrderPlaced(7, "book"), ct);

        // act
        var inTransaction = await db.ReadOutboxMessagesAsync(ct);
        var outside = await ReadAsync<TestDbContext>(host, ct);
        await transaction.RollbackAsync(ct);
        var afterRollback = await db.ReadOutboxMessagesAsync(ct);

        // assert
        Assert.Equal([new OrderPlaced(7, "book")], inTransaction.Select(m => Deserialize(host, m)));
        Assert.Empty(outside);
        Assert.Empty(afterRollback);
    }

    [Fact]
    public async Task ReadOutboxMessagesAsync_Should_UseMappedTableAndColumns_When_ModelRenamesThem()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var host = await StartAsync<RenamedOutboxDbContext>(connectionString);
        await PublishAsync<RenamedOutboxDbContext>(host, new OrderPlaced(7, "book"), ct);

        // act
        var messages = await ReadAsync<RenamedOutboxDbContext>(host, ct);

        // assert
        Assert.Equal([new OrderPlaced(7, "book")], messages.Select(m => Deserialize(host, m)));
        Assert.Equal(1, await CountAsync(connectionString, "\"messaging\".\"relay_queue\"", ct));
    }

    [Fact]
    public async Task ReadOutboxMessagesAsync_Should_ReturnAttemptCount_When_DispatchFailedBefore()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var host = await StartAsync<TestDbContext>(connectionString);
        var id = await MessageRows.InsertOutboxAsync(
            connectionString,
            new MessageEnvelope
            {
                MessageId = "retried",
                MessageType = TypePrefix + "order-placed",
                ContentType = MessageContentType.Json.Value,
                DestinationAddress = "nowhere://unknown",
                Body = JsonSerializer.SerializeToUtf8Bytes(new OrderPlaced(7, "book"))
            },
            timesSent: 3,
            ct);

        // act
        var messages = await ReadAsync<TestDbContext>(host, ct);

        // assert
        var message = Assert.Single(messages);
        Assert.Equal(id, message.Id);
        Assert.Equal((3, null), (message.TimesSent, message.TransactionId));
        Assert.Equal("retried", message.Envelope.MessageId);
        Assert.Equal(new OrderPlaced(7, "book"), Deserialize(host, message));
    }

    [Fact]
    public async Task ReadOutboxMessagesAsync_Should_Throw_When_EnvelopeCannotBeParsed()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var host = await StartAsync<TestDbContext>(connectionString);
        await MessageRows.InsertOutboxAsync(connectionString, """{"unknown":1}""", 0, ct);

        // act
        var error = await Record.ExceptionAsync(() => ReadAsync<TestDbContext>(host, ct));

        // assert
        Assert.IsType<JsonException>(error, exactMatch: false);
    }

    private static object Deserialize(IServiceProvider host, PersistedOutboxMessage message)
    {
        var runtime = host.GetRequiredService<IMessagingRuntime>();
        var envelope = message.Envelope;
        var type = runtime.GetMessageType(envelope.MessageType)!;
        return type.GetSerializer(MessageContentType.Parse(envelope.ContentType)!)!.Deserialize(envelope.Body)!;
    }

    private static string Describe(IReadOnlyHeaders? headers)
        => headers is null
            ? "(none)"
            : string.Join(
                ",",
                headers.Select(h => $"{h.Key}={h.Value}").Order(StringComparer.Ordinal));

    private static async Task PublishAsync<TContext>(
        IServiceProvider host,
        OrderPlaced message,
        CancellationToken cancellationToken)
        where TContext : DbContext
    {
        await using var scope = host.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await bus.PublishAsync(message, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task<IReadOnlyList<PersistedOutboxMessage>> ReadAsync<TContext>(
        IServiceProvider host,
        CancellationToken cancellationToken)
        where TContext : DbContext
    {
        await using var scope = host.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        return await db.ReadOutboxMessagesAsync(cancellationToken);
    }

    private static async Task WaitForRelayTransactionAsync(
        string connectionString,
        CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """SELECT "id" FROM "outbox_messages" FOR UPDATE""";
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<long> CountAsync(
        string connectionString,
        string table,
        CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table}";
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task<ServiceProvider> StartAsync<TContext>(string connectionString)
        where TContext : DbContext
    {
        var ct = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddSingleton<Deliveries>();
        services.AddDbContext<TContext>(o => o.UseTestNpgsql(connectionString));
        services.AddMessageBus()
            .AddEntityFramework<TContext>(ef => ef.UsePostgresOutbox())
            .AddEventHandler<OrderPlacedHandler>()
            .AddRequestHandler<ShipOrderHandler>()
            .AddInMemory();
        var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        await db.Database.EnsureCreatedAsync(ct);
        await ((MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>()).StartAsync(ct);
        return provider;
    }

    public sealed record OrderPlaced(int OrderId, string Item);

    public sealed record ShipOrder(int OrderId, string Carrier) : IEventRequest;

    public sealed class Deliveries
    {
        public TaskCompletionSource<OrderPlaced> Placed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class OrderPlacedHandler(Deliveries deliveries) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            deliveries.Placed.TrySetResult(message);
            return default;
        }
    }

    public sealed class ShipOrderHandler : IEventRequestHandler<ShipOrder>
    {
        public ValueTask HandleAsync(ShipOrder request, CancellationToken cancellationToken)
            => default;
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
}
