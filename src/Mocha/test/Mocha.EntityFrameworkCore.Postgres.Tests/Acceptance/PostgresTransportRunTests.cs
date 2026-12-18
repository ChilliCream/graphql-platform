using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.TestHelpers;
using Mocha.Testing;
using Mocha.Transport.Postgres;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

public sealed class PostgresTransportRunTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly TestRunOptions s_shortTimeout = new() { Timeout = TimeSpan.FromSeconds(5) };

    [Fact]
    [Trait("KnownDefect", "B3")]
    public async Task RunAsync_Should_ReturnAfterDownstreamConsumers_When_DownstreamQueueIsBusy()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        var tracker = new MessageTracker();
        var plug = new Plug();
        await using var host = await AcceptanceHost.StartAsync((services, bus) =>
        {
            services.AddSingleton(plug);
            bus.AddMessageTracking(tracker)
                .AddEventHandler<StepAHandler>()
                .AddEventHandler<StepBHandler>()
                .AddEventHandler<StepCHandler>()
                .AddPostgres(t => t.ConnectionString(connectionString));
        });
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(new StepB(0, Plug: true), ct);
        await plug.Entered.WaitAsync(AcceptanceHost.Deadline, ct);
        await using var session = tracker.BeginSession(AcceptanceHost.Deadline);

        // act
        var pending = tracker.RunAsync(() => bus.PublishAsync(new StepA(1), ct), ct);
        await session.WaitForAsync(
            m => m.Stage == MessageStage.Received && m.Message is StepA,
            "receive of StepA to close",
            ct);
        plug.Release();

        // assert
        await KnownDefect.ExpectAsync<MessageTrackingException>("B3", async () =>
        {
            var run = await pending;
            run.ShouldHaveConsumed<StepB>(b => b.Id == 1);
            run.ShouldHaveConsumed<StepC>(c => c.Id == 1);
            Assert.Throws<MessageTrackingException>(run.ShouldNotHaveConsumed<StepC>);
        });
    }

    [Fact]
    [Trait("KnownDefect", "B3")]
    public async Task RunAsync_Should_ReturnAfterConsumerOnAnotherHost_When_ItsQueueIsBusy()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        var plug = new Plug();
        await using var hosts = await StartOrdersAndShippingAsync(tracker, plug);
        await using var scope = hosts.Orders.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(new OrderPlaced(0, Plug: true), ct);
        await plug.Entered.WaitAsync(AcceptanceHost.Deadline, ct);
        await using var session = tracker.BeginSession(AcceptanceHost.Deadline);

        // act
        var pending = tracker.RunAsync(() => bus.PublishAsync(new OrderPlaced(1), ct), ct);
        await session.WaitForAsync(
            m => m.Stage == MessageStage.Received && m.Host == "orders" && m.Message is OrderPlaced { Id: 1 },
            "receive of OrderPlaced on orders to close",
            ct);
        plug.Release();

        // assert
        await KnownDefect.ExpectAsync<MessageTrackingException>("B3", async () =>
        {
            var run = await pending;
            run.ShouldHaveConsumed<OrderPlaced, ShippingHandler>(o => o.Id == 1);
            run.ShouldHavePublished<OrderShipped>(s => s.Id == 1);
            Assert.Throws<MessageTrackingException>(run.ShouldNotHavePublished<OrderShipped>);
        });
    }

    [Fact]
    [Trait("KnownDefect", "B3")]
    public async Task RunAsync_Should_ReturnAfterSecondHopOnAnotherHost_When_ItsQueueIsBusy()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        var plug = new Plug();
        await using var hosts = await StartOrdersAndShippingAsync(tracker, plug);
        await using var scope = hosts.Orders.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(new OrderShipped(0, Plug: true), ct);
        await plug.Entered.WaitAsync(AcceptanceHost.Deadline, ct);
        await using var session = tracker.BeginSession(AcceptanceHost.Deadline);

        // act
        var pending = tracker.RunAsync(() => bus.PublishAsync(new OrderPlaced(1), ct), ct);
        await session.WaitForAsync(
            m => m.Stage == MessageStage.Received && m.Host == "shipping" && m.Message is OrderPlaced { Id: 1 },
            "receive of OrderPlaced on shipping to close",
            ct);
        plug.Release();

        // assert
        await KnownDefect.ExpectAsync<MessageTrackingException>("B3", async () =>
        {
            var run = await pending;
            run.ShouldHaveConsumed<OrderShipped>(s => s.Id == 1);
            Assert.Throws<MessageTrackingException>(run.ShouldNotHaveConsumed<OrderShipped>);
        });
    }

    [Fact]
    [Trait("KnownDefect", "B6")]
    public async Task RunAsync_Should_Complete_When_PostgresTransportDeliversScheduledMessage()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        var tracker = new MessageTracker();
        await using var host = await AcceptanceHost.StartAsync((_, bus) =>
            bus.AddMessageTracking(tracker)
                .AddEventHandler<ReminderHandler>()
                .AddPostgres(t => t.ConnectionString(connectionString)));
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var due = new PublishOptions { ScheduledTime = DateTimeOffset.UtcNow.AddMinutes(-1) };

        // act
        var pending = tracker.RunAsync(() => bus.PublishAsync(new Reminder(1), due, ct), s_shortTimeout, ct);

        // assert
        await KnownDefect.ExpectAsync<MessageTrackingException>("B6", async () =>
        {
            var run = await pending;
            Assert.Single(run.Consumed<Reminder>());
        });
    }

    private async Task<Hosts> StartOrdersAndShippingAsync(MessageTracker tracker, Plug plug)
    {
        var connectionString = await fixture.CreateDatabaseAsync();
        var shipping = await AcceptanceHost.StartAsync((services, bus) =>
        {
            services.AddSingleton(plug);
            bus.AddMessageTracking(tracker, "shipping")
                .AddEventHandler<ShippingHandler>()
                .AddEventHandler<ShippedHandler>()
                .AddPostgres(t => t.ConnectionString(connectionString));
        });
        var orders = await AcceptanceHost.StartAsync((_, bus) =>
            bus.AddMessageTracking(tracker, "orders")
                .AddEventHandler<AuditHandler>()
                .AddPostgres(t => t.ConnectionString(connectionString)));
        return new Hosts(orders, shipping);
    }

    public sealed record StepA(int Id);

    public sealed record StepB(int Id, bool Plug = false);

    public sealed record StepC(int Id);

    public sealed record OrderPlaced(int Id, bool Plug = false);

    public sealed record OrderShipped(int Id, bool Plug = false);

    public sealed record Reminder(int Id);

    public sealed class Plug
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Entered => _entered.Task;

        public void Release() => _released.TrySetResult();

        public Task HoldAsync(CancellationToken cancellationToken)
        {
            _entered.TrySetResult();
            return _released.Task.WaitAsync(cancellationToken);
        }
    }

    public sealed class StepAHandler(IMessageBus bus) : IEventHandler<StepA>
    {
        public ValueTask HandleAsync(StepA message, CancellationToken cancellationToken)
            => bus.PublishAsync(new StepB(message.Id), cancellationToken);
    }

    public sealed class StepBHandler(IMessageBus bus, Plug plug) : IEventHandler<StepB>
    {
        public async ValueTask HandleAsync(StepB message, CancellationToken cancellationToken)
        {
            if (message.Plug)
            {
                await plug.HoldAsync(cancellationToken);
                return;
            }

            await bus.PublishAsync(new StepC(message.Id), cancellationToken);
        }
    }

    public sealed class StepCHandler : IEventHandler<StepC>
    {
        public ValueTask HandleAsync(StepC message, CancellationToken cancellationToken) => default;
    }

    public sealed class AuditHandler : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken) => default;
    }

    public sealed class ShippingHandler(IMessageBus bus, Plug plug) : IEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            if (message.Plug)
            {
                await plug.HoldAsync(cancellationToken);
                return;
            }

            await bus.PublishAsync(new OrderShipped(message.Id), cancellationToken);
        }
    }

    public sealed class ShippedHandler(Plug plug) : IEventHandler<OrderShipped>
    {
        public async ValueTask HandleAsync(OrderShipped message, CancellationToken cancellationToken)
        {
            if (message.Plug)
            {
                await plug.HoldAsync(cancellationToken);
            }
        }
    }

    public sealed class ReminderHandler : IEventHandler<Reminder>
    {
        public ValueTask HandleAsync(Reminder message, CancellationToken cancellationToken) => default;
    }

    private sealed record Hosts(AcceptanceHost Orders, AcceptanceHost Shipping) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Orders.DisposeAsync();
            await Shipping.DisposeAsync();
        }
    }
}
