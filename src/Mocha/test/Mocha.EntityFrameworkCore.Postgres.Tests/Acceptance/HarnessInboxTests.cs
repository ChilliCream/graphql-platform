using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Inbox;
using Mocha.Testing;
using Mocha.Transport.Postgres;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

public sealed class HarnessInboxTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RedeliverAsync_Should_NotRunTheHandler_When_TheInboxFindsTheDuplicate()
    {
        // arrange
        var handled = new ConcurrentQueue<int>();
        var connectionString = await fixture.CreateDatabaseAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(handled);
        services.AddDbContext<TestDbContext>(o => o.UseTestNpgsql(connectionString));
        var bus = services.AddMessageBusTestHarness().AddMessageBus();
        bus.AddEntityFramework<TestDbContext>(
            ef =>
            {
                ef.UseTransaction();
                ef.UsePostgresInbox();
            });
        bus.AddEventHandler<OrderPlacedHandler>();
        bus.AddPostgres(t => t.ConnectionString(connectionString));
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            await db.Database.EnsureCreatedAsync(TestToken);
        }

        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await harness.StartAsync(TestToken);
        await using (var scope = provider.CreateAsyncScope())
        {
            var publisher = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            await publisher.PublishAsync(new OrderPlaced(1), TestToken);
        }

        await harness.WaitUntilIdleAsync(TestToken);
        var first = Assert.Single(harness.Consumed<OrderPlaced>());

        // act
        await harness.RedeliverAsync(first, TestToken);
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Single(harness.Consumed<OrderPlaced>());
        Assert.Equal([1], handled);
        harness.Verify();
    }

    public sealed record OrderPlaced(int Id);

    public sealed class OrderPlacedHandler(ConcurrentQueue<int> handled)
        : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            handled.Enqueue(message.Id);
            return default;
        }
    }
}
