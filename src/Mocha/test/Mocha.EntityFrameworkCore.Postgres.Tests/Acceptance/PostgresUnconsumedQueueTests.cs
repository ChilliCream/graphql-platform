using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Testing;
using Mocha.Transport.Postgres;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

public sealed class PostgresUnconsumedQueueTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string AuditQueue = "mocha.entity-framework-core.postgres.tests.audit";
    private const string AuditAddress = "postgres://localhost:5432/q/" + AuditQueue;

    private static readonly TestRunOptions s_options = new()
    {
        Timeout = TimeSpan.FromMinutes(1),
        StopTimeout = TimeSpan.FromMinutes(1)
    };

    [Fact]
    public async Task RunAsync_Should_FailNamingTheQueue_When_EarlierHostLeftAQueueNobodyConsumes()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        var connectionString = await fixture.CreateDatabaseAsync();
        var earlier = await StartAsync(null, connectionString, b => b.AddEventHandler<AuditHandler>());
        await earlier.DisposeAsync();

        await using var host = await StartAsync(
            tracker,
            connectionString,
            b => b.AddEventHandler<LedgerHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var error = await Record.ExceptionAsync(
            () => tracker.RunAsync(() => bus.PublishAsync(new Paid(1), ct), s_options, ct));

        // assert
        Assert.Equal(
            "The run queued Paid on " + AuditAddress + ", and no receive endpoint of a tracked "
                + "host consumes that queue, so nothing will handle the message. Register a "
                + "handler for it on a tracked host, or add the queue name '" + AuditQueue
                + "' to TestRunOptions.ExternalQueues when another system consumes the queue.",
            Headline(error));
    }

    [Fact]
    public async Task RunAsync_Should_Complete_When_QueueLeftByEarlierHostIsExternal()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        var connectionString = await fixture.CreateDatabaseAsync();
        var earlier = await StartAsync(tracker, connectionString, b => b.AddEventHandler<AuditHandler>());
        await earlier.DisposeAsync();

        await using var host = await StartAsync(
            tracker,
            connectionString,
            b => b.AddEventHandler<LedgerHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var run = await tracker.RunAsync(
            () => bus.PublishAsync(new Paid(1), ct),
            s_options with { ExternalQueues = [AuditQueue] },
            ct);

        // assert
        run.ShouldHaveConsumed<Paid, LedgerHandler>(p => p.Id == 1);
        Assert.Equal(2, run.Deliveries(MessageDeliveryKind.Enqueued).Count);
        Assert.Single(run.Deliveries(MessageDeliveryKind.Acknowledged));
        Assert.Equal(["LedgerHandler"], run.Consumed<Paid>().Select(m => m.ConsumerName));
        run.ShouldHaveNoFailures();
    }

    [Fact]
    public async Task RunAsync_Should_FailNamingTheQueue_When_FailuresAreAllowed()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var host = await AcceptanceHost.StartAsync((_, b) =>
            b.AddMessageTracking(tracker)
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
        var error = await Record.ExceptionAsync(
            () => tracker.RunAsync(
                () => bus.SendAsync(new Archive(1), ct),
                s_options with { AllowFailures = true },
                ct));

        // assert
        Assert.Equal(
            "The run queued Archive on postgres://localhost:5432/q/archive, and no receive "
                + "endpoint of a tracked host consumes that queue, so nothing will handle the "
                + "message. Register a handler for it on a tracked host, or add the queue name "
                + "'archive' to TestRunOptions.ExternalQueues when another system consumes the "
                + "queue.",
            Headline(error));
    }

    [Fact]
    public async Task RunAsync_Should_ListTheDispatchAsUnrouted_When_ItReachesNoQueue()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var host = await StartAsync(
            tracker,
            connectionString,
            b => b.AddEventHandler<LedgerHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var run = await tracker.RunAsync(
            async () =>
            {
                await bus.PublishAsync(new Cancelled(1), ct);
                await bus.SendAsync(new Archive(2), ct);
            },
            s_options,
            ct);

        // assert
        Assert.Equal([new Cancelled(1), new Archive(2)], run.Unrouted.Select(m => m.Message));
        Assert.Empty(run.Deliveries(MessageDeliveryKind.Enqueued));
        Assert.Empty(run.Consumed);
    }

    [Fact]
    public async Task RunAsync_Should_ReportTheHandlerFailure_When_ErrorQueueHasNoConsumer()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var host = await StartAsync(
            tracker,
            connectionString,
            b => b.AddEventHandler<DecliningHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var error = await Record.ExceptionAsync(
            () => tracker.RunAsync(() => bus.PublishAsync(new Paid(1), ct), s_options, ct));
        var allowed = await tracker.RunAsync(
            () => bus.PublishAsync(new Paid(2), ct),
            s_options with { AllowFailures = true },
            ct);

        // assert
        Assert.Equal(
            "The run failed: Paid HandlerFailed at DecliningHandler: InvalidOperationException: "
                + "declined. Set TestRunOptions.AllowFailures to assert on failures instead.",
            Headline(error));
        Assert.Single(allowed.Deliveries(MessageDeliveryKind.DeadLettered));
        Assert.Single(allowed.Deliveries(MessageDeliveryKind.Acknowledged));
        Assert.Empty(allowed.Unrouted);
    }

    private static string Headline(Exception? error)
    {
        var failed = Assert.IsType<MessageTrackingException>(error);
        return failed.Message[..^(Environment.NewLine.Length + failed.DiagnosticOutput.Length)];
    }

    private static Task<AcceptanceHost> StartAsync(
        MessageTracker? tracker,
        string connectionString,
        Action<IMessageBusHostBuilder> configure)
        => AcceptanceHost.StartAsync((_, bus) =>
        {
            if (tracker is not null)
            {
                bus.AddMessageTracking(tracker);
            }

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
