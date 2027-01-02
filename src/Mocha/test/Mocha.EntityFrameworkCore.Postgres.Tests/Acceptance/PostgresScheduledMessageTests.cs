using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Transport.Postgres;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

public sealed class PostgresScheduledMessageTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task SchedulePublishAsync_Should_DeliverToBothSubscribers_When_TheClockReachesTheDueTime()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var clock = new FakeTimeProvider();
        await using var host = await StartAsync(
            clock,
            b => b.AddEventHandler<ReminderHandler>().AddEventHandler<AuditHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var due = clock.GetUtcNow().AddHours(1);

        // act
        await bus.SchedulePublishAsync(new Reminder(1), due, ct);
        await host.Harness.WaitUntilIdleAsync(ct);
        var scheduled = Assert.Single(host.Harness.Scheduled());
        var consumedBeforeTheDueTime = host.Harness.Consumed();
        await host.Harness.AdvanceAsync(TimeSpan.FromHours(1), ct);

        // assert
        Assert.Equal((new Reminder(1), due), (scheduled.Message, scheduled.ScheduledTime));
        Assert.Empty(consumedBeforeTheDueTime);
        Assert.Equal(
            [typeof(AuditHandler), typeof(ReminderHandler)],
            host.Harness.Consumed().Select(c => c.Handler).OrderBy(h => h.Name));
        Assert.Single(host.Harness.Scheduled());
        host.Harness.Verify();
    }

    [Fact]
    public async Task CancelScheduledMessageAsync_Should_PreventTheDelivery_When_TheClockPassesTheDueTime()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var clock = new FakeTimeProvider();
        await using var host = await StartAsync(
            clock,
            b => b.AddEventHandler<ReminderHandler>().AddEventHandler<AuditHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var due = clock.GetUtcNow().AddHours(1);
        var scheduling = await bus.SchedulePublishAsync(new Reminder(1), due, ct);
        await host.Harness.WaitUntilIdleAsync(ct);

        // act
        var cancelled = await bus.CancelScheduledMessageAsync(scheduling.Token!, ct);
        await host.Harness.AdvanceAsync(TimeSpan.FromHours(1), ct);
        var consumedAfterTheDueTime = host.Harness.Consumed();
        await bus.PublishAsync(new Reminder(2), ct);
        await host.Harness.WaitUntilIdleAsync(ct);

        // assert
        Assert.True(cancelled);
        Assert.Empty(consumedAfterTheDueTime);
        Assert.Equal(new Reminder(1), Assert.Single(host.Harness.Scheduled()).Message);
        Assert.Equal([2, 2], host.Harness.Consumed<Reminder>().Select(c => c.Message.Id));
        host.Harness.Verify();
    }

    [Fact]
    public async Task PublishAsync_Should_ListTheMessageAsScheduled_When_ItReachesNoQueue()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var clock = new FakeTimeProvider();
        await using var host = await StartAsync(clock, b => b.AddEventHandler<ReminderHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var due = new PublishOptions { ScheduledTime = clock.GetUtcNow().AddMinutes(-1) };

        // act
        await bus.PublishAsync(new Unheard(1), due, ct);
        await host.Harness.WaitUntilIdleAsync(ct);

        // assert
        Assert.Equal(new Unheard(1), Assert.Single(host.Harness.Scheduled()).Message);
        Assert.Empty(host.Harness.Published());
        Assert.Empty(host.Harness.Consumed());
        host.Harness.Verify();
    }

    [Fact]
    public async Task AdvanceToNextRedeliveryAsync_Should_RunTheHandlerAgain_When_ItFailedBefore()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartAsync(
            new FakeTimeProvider(),
            b => b.AddResilience(p => p.On<InvalidOperationException>()
                    .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant)
                    .ThenRedeliver([TimeSpan.FromHours(1)]))
                .AddEventHandler<DecliningHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(new Reminder(1), ct);
        await host.Harness.WaitUntilIdleAsync(ct);
        var failedBefore = host.Harness.Failed<Reminder>();
        var scheduledBefore = host.Harness.Scheduled();
        var deadLetteredBefore = host.Harness.DeadLettered();

        // act
        await host.Harness.AdvanceToNextRedeliveryAsync<Reminder>(ct);

        // assert
        Assert.Equal([1, 2], failedBefore.Select(f => f.Attempt));
        Assert.Empty(scheduledBefore);
        Assert.Empty(deadLetteredBefore);
        Assert.Equal([1, 2, 3, 4], host.Harness.Failed<Reminder>().Select(f => f.Attempt));
        Assert.Empty(host.Harness.Consumed());
    }

    private async Task<AcceptanceHost> StartAsync(
        TimeProvider clock,
        Action<IMessageBusHostBuilder> configure)
    {
        var connectionString = await fixture.CreateDatabaseAsync();
        return await AcceptanceHost.StartAsync((services, bus) =>
        {
            services.AddSingleton(clock);
            configure(bus);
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
