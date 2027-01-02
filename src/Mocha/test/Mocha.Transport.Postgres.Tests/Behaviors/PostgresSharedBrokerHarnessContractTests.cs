using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore;
using Mocha.Outbox;
using Mocha.Transport.Postgres.Tests.Helpers;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public sealed class PostgresSharedBrokerHarnessContractTests(PostgresFixture fixture)
    : SharedBrokerHarnessContractTests
{
    protected override async Task<ContractBroker> CreateBrokerAsync()
        => CreateBroker(await fixture.CreateDatabaseAsync($"shared_{Guid.NewGuid():N}"));

    [Fact]
    public async Task WaitUntilIdleAsync_Should_CoverTheMessage_When_TheSenderUsesItsOutbox()
    {
        // arrange
        var gates = new HarnessContractTests.Gates();
        var db = await fixture.CreateDatabaseAsync($"shared_{Guid.NewGuid():N}");
        await using var broker = CreateBroker(db);
        // Before a bus starts, because EF Core creates no table once the database has one.
        await using (var context = new OutboxContext(Options(db.ConnectionString)))
        {
            await context.Database.EnsureCreatedAsync(TestToken);
        }

        await using var orders = await StartHostAsync(
            broker,
            "orders",
            builder =>
            {
                builder.Services.AddDbContext<OutboxContext>(
                    o => o.UseNpgsql(db.ConnectionString));
                builder.AddEntityFramework<OutboxContext>(
                    ef =>
                    {
                        ef.UsePostgresOutbox();
                        ef.UseTransaction();
                    });
            });
        await using var payments = await StartHostAsync(
            broker,
            "payments",
            builder =>
            {
                builder.Services.AddSingleton(gates);
                builder.AddEventHandler<HarnessContractTests.HeldOrderHandler>();
            });
        await using (var scope = orders.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<OutboxContext>();
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            await using var transaction = await context.Database.BeginTransactionAsync(TestToken);
            await bus.PublishAsync(new HarnessContractTests.OrderPlaced("o1"), TestToken);
            await transaction.CommitAsync(TestToken);
        }

        // act
        var wait = WaitForBothAsync(orders, payments);
        var completedWithTheRowOnItsWay = wait.IsCompleted;
        await gates.Started("o1").WaitAsync(TestToken);
        var completedWhileHandled = wait.IsCompleted;
        gates.Release("o1");
        await wait;

        // assert
        Assert.False(completedWithTheRowOnItsWay);
        Assert.False(completedWhileHandled);
        var published = Assert.Single(
            orders.Harness.Published<HarnessContractTests.OrderPlaced>());
        Assert.True(published.ViaOutbox);
        Assert.Single(payments.Harness.Consumed<HarnessContractTests.OrderPlaced>());
    }

    private static ContractBroker CreateBroker(DatabaseContext db)
        => new(
            builder => builder.AddPostgres(t => t.ConnectionString(db.ConnectionString)),
            (builder, queueName) => builder.AddPostgres(
                t =>
                {
                    t.ConnectionString(db.ConnectionString);
                    t.Queue(queueName)
                        .Kind(ReceiveEndpointKind.Error)
                        .Consumer<MovedOrderConsumer>();
                }),
            db.DisposeAsync);

    private static DbContextOptions<OutboxContext> Options(string connectionString)
        => new DbContextOptionsBuilder<OutboxContext>().UseNpgsql(connectionString).Options;

    private sealed class OutboxContext(DbContextOptions<OutboxContext> options)
        : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.AddPostgresOutbox();
    }
}
