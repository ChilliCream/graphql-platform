using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;
using Mocha.Transport.InMemory.Tests.Helpers;
using static Mocha.MessageDeliveryKind;

namespace Mocha.Transport.InMemory.Tests.Behaviors;

public sealed class UnhandledReceiveExceptionTests
{
    private const string Poison = "POISON";
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task PublishAsync_Should_MoveToErrorQueue_When_ReceiveMiddlewareOutsideFaultThrows()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var probe = new Probe();
        await using var provider = await StartAsync(probe);
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new OrderCreated { OrderId = Poison }, ct);
        var failed = await probe.Failed.Task.WaitAsync(s_timeout, ct);

        // assert
        Assert.Equal(Poison, failed.OrderId);
        Assert.Equal(FaultHeaders.ExpectedShape(), FaultHeaders.Shape(failed.Headers));
        Assert.Contains(nameof(InvalidOperationException), (string?)failed.Headers[FaultHeaders.ExceptionType]);
        Assert.Equal("Receive failed deliberately", failed.Headers[FaultHeaders.Message]);
        Assert.Empty(probe.Handled);
    }

    [Fact]
    public async Task PublishAsync_Should_ReportDeadLetteredThenAcknowledged_When_MessageMovesToErrorQueue()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var probe = new Probe();
        await using var provider = await StartAsync(probe);
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new OrderCreated { OrderId = Poison }, ct);
        // The consumer of the error queue can settle before, between or after the events of the
        // source, so the test waits for both queues and orders only the events of the source.
        await probe.SourceSettled.Task.WaitAsync(s_timeout, ct);
        await probe.ErrorQueueSettled.Task.WaitAsync(s_timeout, ct);

        // assert
        var deliveries = probe.Deliveries.Where(d => d.Kind is DeadLettered or Acknowledged or Discarded).ToArray();
        var errorQueueSettlement = (Acknowledged, "/q/handler-q_error", false);
        Assert.Equal(
            [
                (DeadLettered, "/q/handler-q_error", true),
                (Acknowledged, "/q/handler-q", false)
            ],
            deliveries.Where(d => d != errorQueueSettlement));
        Assert.Single(deliveries, d => d == errorQueueSettlement);
    }

    [Fact]
    public async Task PublishAsync_Should_KeepConsuming_When_EarlierMessageMovedToErrorQueue()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var probe = new Probe();
        await using var provider = await StartAsync(probe);
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new OrderCreated { OrderId = Poison }, ct);
        await probe.Failed.Task.WaitAsync(s_timeout, ct);
        await bus.PublishAsync(new OrderCreated { OrderId = "ORD-2" }, ct);
        var handled = await probe.FirstHandled.Task.WaitAsync(s_timeout, ct);

        // assert
        Assert.Equal("ORD-2", handled);
        Assert.Equal(["ORD-2"], probe.Handled);
    }

    private static Task<ServiceProvider> StartAsync(Probe probe)
    {
        var middleware = new ReceiveMiddlewareConfiguration(
            static (context, next) => context.Endpoint.Name == "handler-q"
                ? receive => IsPoison(receive)
                    ? throw new InvalidOperationException("Receive failed deliberately")
                    : next(receive)
                : next,
            "Throwing");

        return InMemoryBusFixture.CreateBusWithTransportAsync(
            b =>
            {
                b.Services.AddSingleton(probe);
                b.AddDiagnosticEventListener(probe);
                b.AddEventHandler<OrderHandler>();
                b.AddConsumer<ErrorSpy>();
                b.ConfigureMessageBus(
                    bus => bus.UseReceive(middleware, before: ReceiveMiddlewares.DeadLetter.Key));
            },
            t =>
            {
                t.Queue("handler-q")
                    .Handler<OrderHandler>()
                    .FaultEndpoint(new Uri("memory:///q/handler-q_error"));

                t.Queue("handler-q_error")
                    .Consumer<ErrorSpy>()
                    .Kind(ReceiveEndpointKind.Error);
            });
    }

    private static bool IsPoison(IReceiveContext context)
        => Encoding.UTF8.GetString(context.Envelope!.Body.Span).Contains(Poison, StringComparison.Ordinal);

    public sealed record FailedOrder(string OrderId, Dictionary<string, object?> Headers);

    public sealed class Probe : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        public TaskCompletionSource<FailedOrder> Failed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<string> FirstHandled { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource SourceSettled { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ErrorQueueSettled { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConcurrentQueue<string> Handled { get; } = new();

        public ConcurrentQueue<(MessageDeliveryKind Kind, string? Path, bool Failed)> Deliveries { get; } = new();

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            var path = delivery.Address?.AbsolutePath;
            Deliveries.Enqueue((delivery.Kind, path, delivery.Exception is not null));

            if (delivery.Kind is Acknowledged && path == "/q/handler-q")
            {
                SourceSettled.TrySetResult();
            }

            if (delivery.Kind is Acknowledged && path == "/q/handler-q_error")
            {
                ErrorQueueSettled.TrySetResult();
            }
        }
    }

    public sealed class OrderHandler(Probe probe) : IEventHandler<OrderCreated>
    {
        public ValueTask HandleAsync(OrderCreated message, CancellationToken cancellationToken)
        {
            probe.Handled.Enqueue(message.OrderId);
            probe.FirstHandled.TrySetResult(message.OrderId);
            return default;
        }
    }

    public sealed class ErrorSpy(Probe probe) : IConsumer<OrderCreated>
    {
        public ValueTask ConsumeAsync(IConsumeContext<OrderCreated> context)
        {
            var headers = new Dictionary<string, object?>();
            foreach (var header in context.Headers)
            {
                headers[header.Key] = header.Value;
            }

            probe.Failed.TrySetResult(new FailedOrder(context.Message.OrderId, headers));
            return default;
        }
    }
}
