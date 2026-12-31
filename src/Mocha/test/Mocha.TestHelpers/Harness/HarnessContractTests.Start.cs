using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Mocha.TestHelpers;

public abstract partial class HarnessContractTests
{
    [Fact]
    public async Task StartAsync_Should_HandlePublishedMessage_When_HostIsStarted()
    {
        // arrange
        var handled = new TaskCompletionSource<string>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var host = await StartHostAsync(
                ContractTopology.Conventions,
                builder =>
                {
                    builder.Services.AddSingleton(handled);
                    builder.AddEventHandler<SignalingOrderHandler>();
                })
            .ConfigureAwait(false);
        await using var hostDisposal = host.ConfigureAwait(false);
        var runtime = (MessagingRuntime)host.Services.GetRequiredService<IMessagingRuntime>();
        // A bus that does not run never calls the handler, so fail here instead of waiting for it.
        Assert.True(runtime.IsStarted);

        // act
        await host
            .RunAsync(bus => bus.PublishAsync(new OrderCreated { OrderId = "o1" }, TestToken))
            .ConfigureAwait(false);
        var orderId = await handled.Task.WaitAsync(TestToken).ConfigureAwait(false);

        // assert
        Assert.Equal("o1", orderId);
        Assert.IsType(TransportType, Assert.Single(runtime.Transports));
    }

    public sealed class SignalingOrderHandler(TaskCompletionSource<string> handled)
        : IEventHandler<OrderCreated>
    {
        public ValueTask HandleAsync(OrderCreated message, CancellationToken cancellationToken)
        {
            handled.TrySetResult(message.OrderId);
            return default;
        }
    }
}
