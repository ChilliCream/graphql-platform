using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.TestHelpers;
using Mocha.Transport.Postgres;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

public sealed class PostgresUnconsumedQueueTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string AuditQueue = "mocha.entity-framework-core.postgres.tests.audit";
    private const string LedgerQueue = "mocha.entity-framework-core.postgres.tests.ledger";

    [Fact]
    public async Task PublishAsync_Should_LetTheWaitReturn_When_AnEarlierHostLeftAQueueNobodyConsumes()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        var earlier = await StartAsync(connectionString, b => b.AddEventHandler<AuditHandler>());
        await earlier.DisposeAsync();

        var recorder = new DeliveryRecorder();
        await using var host = await StartAsync(
            connectionString,
            b => b.AddDiagnosticEventListener(recorder).AddEventHandler<LedgerHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Paid(1), ct);
        await host.Harness.WaitUntilIdleAsync(ct);

        // assert
        Assert.Equal(["/q/" + AuditQueue, "/q/" + LedgerQueue], EnqueuedQueues(recorder));
        Assert.Equal(typeof(LedgerHandler), Assert.Single(host.Harness.Consumed<Paid>()).Handler);
        host.Harness.Verify();
    }

    [Fact]
    public async Task SendAsync_Should_LetTheWaitReturn_When_TheQueueHasNoConsumer()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        await using var host = await AcceptanceHost.StartAsync((_, b) =>
            b.AddDiagnosticEventListener(recorder)
                .AddEventHandler<LedgerHandler>()
                .AddPostgres(t =>
                {
                    t.ConnectionString(connectionString);
                    t.DeclareQueue("archive");
                    t.DispatchEndpoint("archive-dispatch").ToQueue("archive").Send<Archive>();
                }));
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.SendAsync(new Archive(1), ct);
        await host.Harness.WaitUntilIdleAsync(ct);

        // assert
        Assert.Equal(["/q/archive"], EnqueuedQueues(recorder));
        Assert.Equal(new Archive(1), Assert.Single(host.Harness.Sent<Archive>()).Message);
        Assert.Empty(host.Harness.Consumed());
        host.Harness.Verify();
    }

    [Fact]
    public async Task WaitUntilIdleAsync_Should_Return_When_APublishAndASendReachNoQueue()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        await using var host = await StartAsync(
            connectionString,
            b => b.AddDiagnosticEventListener(recorder).AddEventHandler<LedgerHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Cancelled(1), ct);
        await bus.SendAsync(new Archive(2), ct);
        await host.Harness.WaitUntilIdleAsync(ct);

        // assert
        Assert.Equal(new Cancelled(1), Assert.Single(host.Harness.Published()).Message);
        Assert.Equal(new Archive(2), Assert.Single(host.Harness.Sent()).Message);
        Assert.Empty(EnqueuedQueues(recorder));
        host.Harness.Verify();
    }

    [Fact]
    public async Task PublishAsync_Should_ListTheDeadLetter_When_TheErrorQueueHasNoConsumer()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var host = await StartAsync(
            connectionString,
            b => b.AddEventHandler<DecliningHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Paid(1), ct);
        await host.Harness.WaitUntilIdleAsync(ct);

        // assert
        var failed = Assert.Single(host.Harness.Failed<Paid>());
        var deadLettered = Assert.Single(host.Harness.DeadLettered<Paid>());
        Assert.Equal(
            (typeof(DecliningHandler), "declined"),
            (failed.Handler, failed.Exception.Message));
        Assert.Equal(typeof(DecliningHandler), deadLettered.Handler);
        host.Harness.Verify();
    }

    private static IEnumerable<string?> EnqueuedQueues(DeliveryRecorder recorder)
        => recorder.Of(MessageDeliveryKind.Enqueued).Select(f => f.Queue).Order();

    private static Task<AcceptanceHost> StartAsync(
        string connectionString,
        Action<IMessageBusHostBuilder> configure)
        => AcceptanceHost.StartAsync((_, bus) =>
        {
            configure(bus);
            bus.AddPostgres(t => t.ConnectionString(connectionString));
        });

    public sealed record Paid(int Id);

    public sealed record Cancelled(int Id);

    public sealed record Archive(int Id);

    public sealed class LedgerHandler : IEventHandler<Paid>
    {
        public ValueTask HandleAsync(Paid message, CancellationToken cancellationToken) => default;
    }

    public sealed class AuditHandler : IEventHandler<Paid>
    {
        public ValueTask HandleAsync(Paid message, CancellationToken cancellationToken) => default;
    }

    public sealed class DecliningHandler : IEventHandler<Paid>
    {
        public ValueTask HandleAsync(Paid message, CancellationToken cancellationToken)
            => throw new InvalidOperationException("declined");
    }
}
