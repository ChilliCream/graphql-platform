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
        gate.Open(0);
        gate.Open(1);
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await new ServiceCollection()
            .AddSingleton(gate)
            .AddMessageBus()
            .AddEventHandler<GatedOrderCreatedHandler>()
            .AddPostgres(t => t.ConnectionString(db.ConnectionString))
            .BuildTestBusAsync();

        using var scope = bus.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await ReleaseCopyDuringTheNextClaimAsync(db, ct);

        // act
        await messageBus.PublishAsync(new OrderCreated { OrderId = "ORD-1" }, ct);

        // assert
        Assert.True(
            await gate.WaitForEntryAsync(1, s_timeout, ct),
            "Released message was not redelivered after its backoff elapsed");
    }

    // The copy is stored with the claim, so the claim does not return it and nothing notifies the
    // endpoint, and its backoff has elapsed when the endpoint asks for the next wake-up.
    private static async Task ReleaseCopyDuringTheNextClaimAsync(
        DatabaseContext db,
        CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE SEQUENCE released;
            CREATE FUNCTION release_copy() RETURNS trigger AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM mocha_message WHERE consumer_id IS NOT NULL) THEN
                    IF nextval('released') = 1 THEN
                        INSERT INTO mocha_message (body, headers, queue_id, delivery_count, last_delivered)
                        SELECT body, headers, queue_id, 1, now() - INTERVAL '1 hour'
                        FROM mocha_message;
                    END IF;
                END IF;
                RETURN NULL;
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER release_copy AFTER UPDATE ON mocha_message
            FOR EACH STATEMENT EXECUTE FUNCTION release_copy();
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public sealed class DeliveryGate
    {
        private readonly Delivery[] _deliveries = [new(), new()];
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
