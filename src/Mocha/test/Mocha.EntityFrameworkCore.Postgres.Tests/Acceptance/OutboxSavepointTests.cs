#if NET9_0_OR_GREATER
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Outbox;
using Mocha.Testing;
using Mocha.Transport.InMemory;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

public sealed class OutboxSavepointTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Snapshot_Should_NotReportMessageAsCommitted_When_ItsWriteIsRolledBackToAnEarlierSavepoint(
        bool stageWithContext)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        var tracker = new MessageTracker();
        await using var host = await AcceptanceHost.StartAsync(
            (services, bus) =>
            {
                services.AddDbContext<TestDbContext>(o => o.UseTestNpgsql(connectionString));
                bus.AddMessageTracking(tracker)
                    .AddEntityFramework<TestDbContext>(ef => ef.UsePostgresOutbox())
                    .AddEventHandler<OrderPlacedHandler>()
                    .AddInMemory();
            },
            prepare: async provider =>
            {
                await using var scope = provider.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<TestDbContext>().Database.EnsureCreatedAsync(ct);
            });
        await using var session = tracker.BeginSession();

        // act
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await transaction.CreateSavepointAsync("before_publish", ct);
            if (stageWithContext)
            {
                await db.Outbox(bus).PublishAsync(new OrderPlaced(1), ct);
                await db.SaveChangesAsync(ct);
            }
            else
            {
                await bus.PublishAsync(new OrderPlaced(1), ct);
            }

            await transaction.CreateSavepointAsync("after_publish", ct);
            await transaction.RollbackToSavepointAsync("before_publish", ct);
            await transaction.CommitAsync(ct);
        }

        var rows = await MessageRows.CountOutboxAsync(connectionString, ct);
        var observed = session.Snapshot();

        // assert
        var unknown = Assert.Single(observed.Deliveries(MessageDeliveryKind.OutboxOutcomeUnknown));
        Assert.Equal(0, rows);
        Assert.Empty(observed.Deliveries(MessageDeliveryKind.OutboxCommitted));
        Assert.Equal(
            UnknownOutcome(unknown.MessageId),
            Assert.Throws<MessageTrackingException>(observed.Published<OrderPlaced>)
                .Headline());
    }

    private static string UnknownOutcome(string? messageId)
        => $"The outbox outcome of OrderPlaced {messageId} is unknown: the provider could not tell "
            + "whether the transaction that staged the message wrote it, for example after a "
            + "rollback to a savepoint. The tracker cannot say whether the message was published, "
            + "sent or scheduled. Read the database to check for the message or its effect.";

    public sealed record OrderPlaced(int Id);

    public sealed class OrderPlacedHandler : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken) => default;
    }
}
#endif
