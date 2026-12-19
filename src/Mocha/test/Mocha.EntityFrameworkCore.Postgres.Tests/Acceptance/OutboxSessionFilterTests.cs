#if NET9_0_OR_GREATER
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Outbox;
using Mocha.Testing;
using Mocha.Transport.InMemory;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

public sealed class OutboxSessionFilterTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Theory]
    [InlineData(Completion.Commit, 1)]
    [InlineData(Completion.Rollback, 0)]
    [InlineData(Completion.Dispose, 0)]
    public async Task Published_Should_GiveTheUnfilteredAnswer_When_SessionFilterHidesOutboxEvents(
        Completion completion,
        int expected)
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
                var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
                await db.Database.EnsureCreatedAsync(ct);
            });
        await using var unfiltered = tracker.BeginSession(AcceptanceHost.Deadline);
        await using var payloads = tracker.BeginSession(filter: m => m.Message is OrderPlaced);
        await using var dispatches = tracker.BeginSession(
            filter: m => m.Stage == MessageStage.Dispatched);

        // act
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await bus.PublishAsync(new OrderPlaced(1), ct);
            switch (completion)
            {
                case Completion.Commit:
                    await transaction.CommitAsync(ct);
                    break;

                case Completion.Rollback:
                    await transaction.RollbackAsync(ct);
                    break;
            }
        }

        if (completion == Completion.Commit)
        {
            await unfiltered.WaitForConsumedAsync<OrderPlaced, OrderPlacedHandler>(
                cancellationToken: ct);
        }

        var all = unfiltered.Snapshot();
        var byPayload = payloads.Snapshot();
        var byStage = dispatches.Snapshot();
        var rolledBack = all.RolledBack<OrderPlaced>().Count;
        var staged = all.Staged<OrderPlaced>().Count;

        // assert
        Assert.Equal(expected, all.Published<OrderPlaced>().Count);
        Assert.Equal(expected, byPayload.Published<OrderPlaced>().Count);
        Assert.Equal(expected, byStage.Published<OrderPlaced>().Count);
        Assert.Equal(rolledBack, byPayload.RolledBack<OrderPlaced>().Count);
        Assert.Equal(rolledBack, byStage.RolledBack<OrderPlaced>().Count);
        Assert.Equal(staged, byPayload.Staged<OrderPlaced>().Count);
        Assert.Equal(staged, byStage.Staged<OrderPlaced>().Count);
        Assert.All(byPayload.Timeline, m => Assert.IsType<OrderPlaced>(m.Message));
        Assert.All(byStage.Timeline, m => Assert.Equal(MessageStage.Dispatched, m.Stage));
    }

    public enum Completion
    {
        Commit,
        Rollback,
        Dispose
    }

    public sealed record OrderPlaced(int Id);

    public sealed class OrderPlacedHandler : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
            => default;
    }
}
#endif
