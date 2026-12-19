using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.InMemory;

namespace Mocha.Testing.Tests;

public sealed class UnconsumedQueueTests
{
    private static readonly TimeSpan s_deadline = TimeSpan.FromMinutes(1);
    private static readonly TestRunOptions s_options = new() { Timeout = s_deadline };

    [Fact]
    public async Task RunAsync_Should_FailNamingTheQueue_When_FailuresAreAllowed()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<Placed>(_ => { }, "desk"),
            ct);

        // act
        var error = await Record.ExceptionAsync(
            () => host.RunAsync(
                bus => bus.SendAsync(new Archive(1), ct),
                s_options with { AllowFailures = true },
                ct));

        // assert
        var queue = Assert.Single(host.Tracker.Snapshot().Deliveries(MessageDeliveryKind.Enqueued));
        Assert.Equal(
            $"The run queued Archive on {queue.Destination}, and no receive endpoint of a "
                + "tracked host consumes that queue, so nothing will handle the message. "
                + "Register a handler for it on a tracked host, or add the queue name "
                + "'unconsumed-queue-tests.archive' to TestRunOptions.ExternalQueues when "
                + "another system consumes the queue.",
            Assert.IsType<MessageTrackingException>(error).Headline());
    }

    [Fact]
    public async Task RunAsync_Should_Complete_When_UnconsumedQueueIsExternal()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<Placed>(_ => { }, "desk"),
            ct);

        // act
        var run = await host.RunAsync(
            async bus =>
            {
                await bus.SendAsync(new Archive(1), ct);
                await bus.PublishAsync(new Placed(1), ct);
            },
            s_options with { ExternalQueues = ["unconsumed-queue-tests.archive"] },
            ct);

        // assert
        Assert.Equal([new Archive(1)], run.Sent<Archive>().Select(m => m.Message));
        Assert.Equal(["desk"], run.Consumed<Placed>().Select(m => m.ConsumerName));
        Assert.Equal(2, run.Deliveries(MessageDeliveryKind.Enqueued).Count);
        Assert.Single(run.Deliveries(MessageDeliveryKind.Acknowledged));
        Assert.Empty(run.Unrouted);
    }

    [Fact]
    public async Task RunAsync_Should_ListTheDispatchAsUnrouted_When_PublishReachesNoQueue()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddTestEventHandler<Placed>(_ => { }, "desk"),
            ct);

        // act
        var run = await host.RunAsync(bus => bus.PublishAsync(new Cancelled(1), ct), s_options, ct);

        // assert
        Assert.Equal([new Cancelled(1)], run.Unrouted.Select(m => m.Message));
        Assert.Empty(run.Deliveries(MessageDeliveryKind.Enqueued));
        Assert.Empty(run.Consumed);
    }

    [Fact]
    public async Task RunAsync_Should_ReportTheHandlerFailure_When_ErrorQueueHasNoConsumer()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await TopologyHost.StartAsync(
            b => b.AddEventHandler<DecliningHandler>(),
            t => t.Queue("orders")
                .Handler<DecliningHandler>()
                .FaultEndpoint(new Uri("memory:///q/orders_error")),
            ct);

        // act
        var error = await Record.ExceptionAsync(
            () => host.Tracker.RunAsync(
                () => host.Bus.PublishAsync(new Placed(1), ct),
                s_options,
                ct));

        // assert
        Assert.Equal(
            "The run failed: Placed HandlerFailed at DecliningHandler: "
                + "InvalidOperationException: declined. "
                + "Set TestRunOptions.AllowFailures to assert on failures instead.",
            Assert.IsType<MessageTrackingException>(error).Headline());
        Assert.Single(host.Tracker.Snapshot().Deliveries(MessageDeliveryKind.DeadLettered));
    }

    [Fact]
    public async Task RunAsync_Should_NotListTheForwardAsUnrouted_When_FailedMessageGoesToErrorEndpoint()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await TopologyHost.StartAsync(
            b => b.AddEventHandler<DecliningHandler>(),
            t => t.Queue("orders")
                .Handler<DecliningHandler>()
                .FaultEndpoint(new Uri("memory:///q/orders_error")),
            ct);

        // act
        var run = await host.Tracker.RunAsync(
            () => host.Bus.PublishAsync(new Placed(1), ct),
            s_options with { AllowFailures = true },
            ct);

        // assert
        Assert.Single(run.Deliveries(MessageDeliveryKind.DeadLettered));
        Assert.Equal(2, run.Deliveries(MessageDeliveryKind.TransportSent).Count);
        Assert.Single(run.Deliveries(MessageDeliveryKind.Enqueued));
        Assert.Empty(run.Unrouted);
    }

    [Fact]
    public async Task RunAsync_Should_NotListTheForwardAsUnrouted_When_UnhandledMessageGoesToSkippedEndpoint()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await TopologyHost.StartAsync(
            b => b.AddEventHandler<PlacedHandler>(),
            t =>
            {
                t.Queue("orders")
                    .Handler<PlacedHandler>()
                    .SkippedEndpoint(new Uri("memory:///q/orders_skipped"));
                t.DispatchEndpoint("archive-to-orders").ToQueue("orders").Send<Archive>();
            },
            ct);

        // act
        var run = await host.Tracker.RunAsync(
            () => host.Bus.SendAsync(new Archive(1), ct),
            s_options,
            ct);

        // assert
        Assert.Single(run.Deliveries(MessageDeliveryKind.Skipped));
        Assert.Equal(2, run.Deliveries(MessageDeliveryKind.TransportSent).Count);
        Assert.Single(run.Deliveries(MessageDeliveryKind.Acknowledged));
        Assert.Empty(run.Unrouted);
    }

    public sealed record Placed(int Id);

    public sealed record Cancelled(int Id);

    public sealed record Archive(int Id);

    public sealed class PlacedHandler : IEventHandler<Placed>
    {
        public ValueTask HandleAsync(Placed message, CancellationToken cancellationToken) => default;
    }

    public sealed class DecliningHandler : IEventHandler<Placed>
    {
        public ValueTask HandleAsync(Placed message, CancellationToken cancellationToken)
            => throw new InvalidOperationException("declined");
    }

    private sealed class TopologyHost(
        ServiceProvider provider,
        IAsyncDisposable running,
        MessageTracker tracker)
        : IAsyncDisposable
    {
        private readonly AsyncServiceScope _scope = provider.CreateAsyncScope();

        public MessageTracker Tracker => tracker;

        public IMessageBus Bus => _scope.ServiceProvider.GetRequiredService<IMessageBus>();

        public static async Task<TopologyHost> StartAsync(
            Action<IMessageBusHostBuilder> handlers,
            Action<IInMemoryMessagingTransportDescriptor> topology,
            CancellationToken cancellationToken)
        {
            var tracker = new MessageTracker();
            var services = new ServiceCollection();
            var builder = services.AddMessageBus().AddMessageTracking(tracker);
            handlers(builder);
            builder.AddInMemory(topology);
            var provider = services.BuildServiceProvider(validateScopes: true);
            return new(provider, await provider.StartMessageBusAsync(cancellationToken), tracker);
        }

        public async ValueTask DisposeAsync()
        {
            await _scope.DisposeAsync();
            await running.DisposeAsync();
            await provider.DisposeAsync();
        }
    }
}
