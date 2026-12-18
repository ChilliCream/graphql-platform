using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.Postgres.Tests.Helpers;
using Npgsql;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public class RedeliveryWakeupTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);
    private readonly PostgresFixture _fixture;

    public RedeliveryWakeupTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Receive_Should_RedeliverReleasedMessage_When_BackoffElapsesBeforeNextWakeupIsQueried()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var gate = new DeliveryGate();
        gate.Open(2);
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await new ServiceCollection()
            .AddSingleton(gate)
            .AddMessageBus()
            .AddEventHandler<GatedOrderCreatedHandler>()
            .AddPostgres(t => t.ConnectionString(db.ConnectionString))
            .BuildTestBusAsync();

        var queueName = bus.Transport.ReceiveEndpoints
            .OfType<PostgresReceiveEndpoint>()
            .Single(endpoint => endpoint.Kind == ReceiveEndpointKind.Default)
            .Queue.Name;
        using var notifications = new SemaphoreSlim(0);
        using var subscription = bus.Transport.NotificationListener.Subscribe(name =>
        {
            if (name == queueName)
            {
                notifications.Release();
            }
        });

        using var scope = bus.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        await messageBus.PublishAsync(new OrderCreated { OrderId = "ORD-1" }, ct);
        Assert.True(await gate.WaitForEntryAsync(0, s_timeout, ct), "First message was not delivered");
        await messageBus.PublishAsync(new OrderCreated { OrderId = "ORD-2" }, ct);
        Assert.True(await notifications.WaitAsync(s_timeout, ct), "First notification was not received");
        Assert.True(await notifications.WaitAsync(s_timeout, ct), "Second notification was not received");
        gate.Open(0);
        Assert.True(await gate.WaitForEntryAsync(1, s_timeout, ct), "Second message was not delivered");

        // act
        await InsertReleasedMessageWithElapsedBackoffAsync(db, queueName, ct);
        gate.Open(1);

        // assert
        Assert.True(
            await gate.WaitForEntryAsync(2, s_timeout, ct),
            "Released message was not redelivered after its backoff elapsed");
    }

    private static async Task InsertReleasedMessageWithElapsedBackoffAsync(
        DatabaseContext db,
        string queueName,
        CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO mocha_message (body, headers, queue_id, delivery_count, last_delivered)
            SELECT m.body, m.headers, m.queue_id, 1, now() AT TIME ZONE 'utc' - INTERVAL '1 hour'
            FROM mocha_message m
            INNER JOIN mocha_queue q ON m.queue_id = q.id
            WHERE q.name = @queue_name
            """;
        command.Parameters.AddWithValue("queue_name", queueName);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(cancellationToken));
    }

    public sealed class DeliveryGate
    {
        private readonly Delivery[] _deliveries = [new(), new(), new()];
        private int _count;

        public async Task<bool> WaitForEntryAsync(int index, TimeSpan timeout, CancellationToken cancellationToken)
        {
            try
            {
                await _deliveries[index].Entered.Task.WaitAsync(timeout, cancellationToken);
                return true;
            }
            catch (TimeoutException)
            {
                return false;
            }
        }

        public void Open(int index) => _deliveries[index].Opened.TrySetResult();

        public Task HoldAsync(CancellationToken cancellationToken)
        {
            var delivery = _deliveries[Interlocked.Increment(ref _count) - 1];
            delivery.Entered.TrySetResult();
            return delivery.Opened.Task.WaitAsync(cancellationToken);
        }

        private sealed class Delivery
        {
            public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public TaskCompletionSource Opened { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public sealed class GatedOrderCreatedHandler(DeliveryGate gate) : IEventHandler<OrderCreated>
    {
        public async ValueTask HandleAsync(OrderCreated message, CancellationToken cancellationToken)
        {
            await gate.HoldAsync(cancellationToken);
        }
    }
}
