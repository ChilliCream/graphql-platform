#if NET9_0_OR_GREATER
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Outbox;
using Mocha.Testing;
using Mocha.Transport.InMemory;
using Npgsql;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

public sealed class OutboxUnknownOutcomeTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly TestRunOptions s_options = new() { Timeout = TimeSpan.FromMinutes(1) };

    [Fact]
    public async Task RunAsync_Should_NotWaitForTheMessage_When_ItsOutboxOutcomeIsUnknown()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(tracker);

        // act
        var run = await tracker.RunAsync(
            () => PublishWithUnknownOutcomeAsync(host, writeSurvives: false, ct),
            s_options,
            ct);

        // assert
        Assert.Single(run.Deliveries(MessageDeliveryKind.OutboxOutcomeUnknown));
        Assert.Empty(run.Deliveries(MessageDeliveryKind.OutboxCommitted));
        Assert.Empty(run.Consumed);
    }

    [Fact]
    public async Task RunAsync_Should_WaitForTheConsumer_When_RelaySendsMessageWithUnknownOutcomeInsideTheRun()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(tracker);
        await using var session = tracker.BeginSession(AcceptanceHost.Deadline);

        // act
        var run = await tracker.RunAsync(
            async () =>
            {
                await PublishWithUnknownOutcomeAsync(host, writeSurvives: true, ct);
                await session.WaitForDeliveryAsync(MessageDeliveryKind.Enqueued, cancellationToken: ct);
            },
            s_options,
            ct);
        var outside = Record.Exception(tracker.ShouldHaveNoWorkOutsideRuns);

        // assert
        Assert.Single(run.Deliveries(MessageDeliveryKind.OutboxOutcomeUnknown));
        Assert.Empty(run.Deliveries(MessageDeliveryKind.OutboxCommitted));
        Assert.Single(run.Consumed<OrderPlaced>());
        Assert.Null(outside);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShouldHavePublished_Should_SayTheOutcomeIsUnknown_When_OutboxOutcomeIsUnknown(
        bool writeSurvives)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(tracker);
        await using var session = tracker.BeginSession(AcceptanceHost.Deadline);
        var run = await tracker.RunAsync(
            async () =>
            {
                await PublishWithUnknownOutcomeAsync(host, writeSurvives, ct);
                if (writeSurvives)
                {
                    await session.WaitForDeliveryAsync(MessageDeliveryKind.Enqueued, cancellationToken: ct);
                }
            },
            s_options,
            ct);
        var unknown = run.Deliveries(MessageDeliveryKind.OutboxOutcomeUnknown).Single();

        // act
        var failure = Record.Exception(() => run.ShouldHavePublished<OrderPlaced>());

        // assert
        Assert.Equal(
            UnknownOutcome(unknown.MessageId),
            Assert.IsType<MessageTrackingException>(failure).Headline());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShouldNotHavePublished_Should_SayTheOutcomeIsUnknown_When_OutboxOutcomeIsUnknown(
        bool writeSurvives)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(tracker);
        await using var session = tracker.BeginSession(AcceptanceHost.Deadline);
        var run = await tracker.RunAsync(
            async () =>
            {
                await PublishWithUnknownOutcomeAsync(host, writeSurvives, ct);
                if (writeSurvives)
                {
                    await session.WaitForDeliveryAsync(MessageDeliveryKind.Enqueued, cancellationToken: ct);
                }
            },
            s_options,
            ct);
        var unknown = run.Deliveries(MessageDeliveryKind.OutboxOutcomeUnknown).Single();

        // act
        var failure = Record.Exception(run.ShouldNotHavePublished<OrderPlaced>);

        // assert
        Assert.Equal(
            UnknownOutcome(unknown.MessageId),
            Assert.IsType<MessageTrackingException>(failure).Headline());
    }

    private async Task<AcceptanceHost> StartAsync(MessageTracker tracker)
    {
        var connectionString = await fixture.CreateDatabaseAsync();
        return await AcceptanceHost.StartAsync(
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
                await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            });
    }

    // The context is gone before the transaction of the application ends, so nobody can tell what
    // became of the row.
    private static async ValueTask PublishWithUnknownOutcomeAsync(
        AcceptanceHost host,
        bool writeSurvives,
        CancellationToken cancellationToken)
    {
        await using var connectionScope = host.Services.CreateAsyncScope();
        var connectionString = connectionScope.ServiceProvider
            .GetRequiredService<TestDbContext>()
            .Database.GetConnectionString();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            db.Database.SetDbConnection(connection);
            await db.Database.UseTransactionAsync(transaction, cancellationToken);
            await bus.PublishAsync(new OrderPlaced(1), cancellationToken);
        }

        if (writeSurvives)
        {
            await transaction.CommitAsync(cancellationToken);
            // EF Core does not see this commit, so the relay has to be told.
            host.Services.GetRequiredKeyedService<IOutboxSignal>(typeof(TestDbContext)).Set();
        }
        else
        {
            await transaction.RollbackAsync(cancellationToken);
        }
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
