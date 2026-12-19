using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Testing;
using Mocha.Transport.Postgres;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

public sealed class PostgresScheduledRunTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly TestRunOptions s_options = new()
    {
        Timeout = TimeSpan.FromMinutes(1),
        StopTimeout = TimeSpan.FromMinutes(1)
    };

    [Fact]
    public async Task RunAsync_Should_ListTheMessageAsScheduled_When_ItIsDueLater()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(
            tracker,
            b => b.AddEventHandler<ReminderHandler>().AddEventHandler<AuditHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var later = DateTimeOffset.UtcNow.AddHours(1);

        // act
        var run = await tracker.RunAsync(
            async () => await bus.SchedulePublishAsync(new Reminder(1), later, ct),
            s_options,
            ct);

        // assert
        Assert.Equal([typeof(Reminder)], run.Scheduled.Select(m => m.MessageType));
        Assert.Equal(2, run.Deliveries(MessageDeliveryKind.Enqueued).Count);
        Assert.Empty(run.Consumed);
        Assert.Null(Record.Exception(tracker.ShouldHaveNoWorkOutsideRuns));
    }

    [Fact]
    public async Task RunAsync_Should_ForgetTheScheduledMessage_When_ItIsCancelled()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(
            tracker,
            b => b.AddEventHandler<ReminderHandler>().AddEventHandler<AuditHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var later = DateTimeOffset.UtcNow.AddHours(1);
        string? token = null;
        var scheduling = await tracker.RunAsync(
            async () => token = (await bus.SchedulePublishAsync(new Reminder(1), later, ct)).Token,
            s_options,
            ct);

        // act
        var cancelling = await tracker.RunAsync(
            async () => await bus.CancelScheduledMessageAsync(token!, ct),
            s_options,
            ct);
        var next = await tracker.RunAsync(
            () => bus.PublishAsync(new Reminder(2), ct),
            s_options,
            ct);

        // assert
        Assert.Single(scheduling.Scheduled);
        Assert.Single(cancelling.Deliveries(MessageDeliveryKind.ScheduleCancelled));
        Assert.Empty(cancelling.Scheduled);
        Assert.Equal(2, next.Consumed<Reminder>().Count(m => m.Message is Reminder { Id: 2 }));
        Assert.Empty(next.Scheduled);
    }

    [Fact]
    public async Task RunAsync_Should_ListTheMessageAsUnrouted_When_ScheduledPublishReachesNoQueue()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(tracker, b => b.AddEventHandler<ReminderHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var due = new PublishOptions { ScheduledTime = DateTimeOffset.UtcNow.AddMinutes(-1) };

        // act
        var run = await tracker.RunAsync(
            () => bus.PublishAsync(new Unheard(1), due, ct),
            s_options,
            ct);

        // assert
        Assert.Equal([new Unheard(1)], run.Unrouted.Select(m => m.Message));
        Assert.Empty(run.Scheduled);
        Assert.Empty(run.Deliveries(MessageDeliveryKind.Enqueued));
    }

    [Fact]
    public async Task RunAsync_Should_ListTheRedeliveryAsScheduled_When_HandlerFailsAndFailuresAreAllowed()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var host = await StartAsync(
            tracker,
            b => b.AddResilience(p => p.On<InvalidOperationException>()
                    .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant)
                    .ThenRedeliver([TimeSpan.FromHours(1)]))
                .AddEventHandler<DecliningHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var run = await tracker.RunAsync(
            () => bus.PublishAsync(new Reminder(1), ct),
            s_options with { AllowFailures = true },
            ct);

        // assert
        Assert.Equal(2, run.Failed<Reminder>().Count(m => m.Stage == MessageStage.Failed));
        Assert.Single(run.Deliveries(MessageDeliveryKind.Redelivered));
        Assert.Equal([typeof(Reminder)], run.Scheduled.Select(m => m.MessageType));
        Assert.Single(run.Deliveries(MessageDeliveryKind.Acknowledged));
        Assert.Empty(run.Consumed);
    }

    private async Task<AcceptanceHost> StartAsync(
        MessageTracker tracker,
        Action<IMessageBusHostBuilder> configure)
    {
        var connectionString = await fixture.CreateDatabaseAsync();
        return await AcceptanceHost.StartAsync((_, bus) =>
        {
            configure(bus.AddMessageTracking(tracker));
            bus.AddPostgres(t => t.ConnectionString(connectionString));
        });
    }

    public sealed record Reminder(int Id);

    public sealed record Unheard(int Id);

    public sealed class ReminderHandler : IEventHandler<Reminder>
    {
        public ValueTask HandleAsync(Reminder message, CancellationToken cancellationToken) => default;
    }

    public sealed class AuditHandler : IEventHandler<Reminder>
    {
        public ValueTask HandleAsync(Reminder message, CancellationToken cancellationToken) => default;
    }

    public sealed class DecliningHandler : IEventHandler<Reminder>
    {
        public ValueTask HandleAsync(Reminder message, CancellationToken cancellationToken)
            => throw new InvalidOperationException("declined");
    }
}
