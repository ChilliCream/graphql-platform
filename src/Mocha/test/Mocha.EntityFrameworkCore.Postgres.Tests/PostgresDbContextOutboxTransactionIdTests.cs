#if NET9_0_OR_GREATER
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Outbox;
using Mocha.Transport.InMemory;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class PostgresDbContextOutboxTransactionIdTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SaveChangesAsync_Should_ShareTransactionId_When_MessagesAreStagedForOneSave()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var provider = await CreateProviderAsync(connectionString);
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();

        // act
        await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
        await db.Outbox(bus).PublishAsync(new OrderPlaced(2), TestToken);
        await db.SaveChangesAsync(TestToken);

        // assert
        var rows = await MessageRows.ReadOutboxAsync(connectionString, TestToken);
        var transactionId = Assert.Single(rows.Select(r => r.TransactionId).Distinct());
        Assert.Equal(2, rows.Count);
        Assert.Contains(transactionId, rows.Select(r => (Guid?)r.Id));
    }

    [Fact]
    public async Task SaveChangesAsync_Should_UseNewTransactionId_When_MessagesAreStagedForSeparateSaves()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var provider = await CreateProviderAsync(connectionString);
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();

        // act
        await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
        await db.SaveChangesAsync(TestToken);
        await db.Outbox(bus).PublishAsync(new OrderPlaced(2), TestToken);
        await db.SaveChangesAsync(TestToken);

        // assert
        var rows = await MessageRows.ReadOutboxAsync(connectionString, TestToken);
        Assert.Equal([rows[0].Id, rows[1].Id], rows.Select(r => r.TransactionId));
    }

    [Fact]
    public async Task SaveChangesAsync_Should_UseDatabaseTransactionId_When_SavedInsideTransaction()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var provider = await CreateProviderAsync(connectionString);
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        Guid expected;

        // act
        // the second message is written by the bus, the others are staged in the context
        await using (var transaction = await db.Database.BeginTransactionAsync(TestToken))
        {
            expected = transaction.TransactionId;
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            await db.SaveChangesAsync(TestToken);
            await bus.PublishAsync(new OrderPlaced(2), TestToken);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(3), TestToken);
            await db.SaveChangesAsync(TestToken);
            await transaction.CommitAsync(TestToken);
        }

        // assert
        var rows = await MessageRows.ReadOutboxAsync(connectionString, TestToken);
        Assert.Equal([expected, expected, expected], rows.Select(r => r.TransactionId));
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ShareTransactionId_When_SavedInsideTransactionScope()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var provider = await CreateProviderAsync(connectionString);
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();

        // act
        // the second message is written by the bus, the others are staged in the context
        using (var transaction = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            await db.SaveChangesAsync(TestToken);
            await bus.PublishAsync(new OrderPlaced(2), TestToken);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(3), TestToken);
            await db.SaveChangesAsync(TestToken);
            transaction.Complete();
        }

        // assert
        var rows = await MessageRows.ReadOutboxAsync(connectionString, TestToken);
        var expected = rows[0].TransactionId;
        Assert.NotNull(expected);
        Assert.Equal([expected, expected, expected], rows.Select(r => r.TransactionId));
    }

    [Fact]
    public async Task PublishAsync_Should_ShareTransactionId_When_TwoContextsWriteInsideOneTransactionScope()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var provider = await CreateProviderAsync(connectionString);
        await using var first = provider.CreateAsyncScope();
        await using var second = provider.CreateAsyncScope();

        // act
        using (var transaction = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await first.ServiceProvider.GetRequiredService<IMessageBus>().PublishAsync(new OrderPlaced(1), TestToken);
            await second.ServiceProvider.GetRequiredService<IMessageBus>().PublishAsync(new OrderPlaced(2), TestToken);
            transaction.Complete();
        }

        // assert
        var rows = await MessageRows.ReadOutboxAsync(connectionString, TestToken);
        var expected = rows[0].TransactionId;
        Assert.NotNull(expected);
        Assert.Equal([expected, expected], rows.Select(r => r.TransactionId));
    }

    private static async Task<ServiceProvider> CreateProviderAsync(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddDbContext<TestDbContext>(o => o.UseTestNpgsql(connectionString));
        var builder = services.AddMessageBus();
        builder.AddEntityFramework<TestDbContext>(ef => ef.UsePostgresOutbox());
        builder.AddInMemory(t =>
        {
            t.DeclareQueue("orders");
            t.DispatchEndpoint("orders").ToQueue("orders").Publish<OrderPlaced>();
        });

        var provider = services.BuildServiceProvider();
        await ((MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>()).StartAsync(TestToken);
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TestDbContext>().Database.EnsureCreatedAsync(TestToken);
        return provider;
    }

    public sealed record OrderPlaced(int OrderId);
}
#endif
