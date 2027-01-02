using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;

namespace Mocha.Testing.Tests;

public sealed class PlayedConsumersTests
{
    [Fact]
    public void On_Should_Throw_When_TheTransportCannotAddAReceiveEndpoint()
    {
        // arrange
        var provider = new ServiceCollection()
            .AddSingleton(DispatchProxy.Create<IMessagingRuntime, FixedRuntime>())
            .BuildServiceProvider();
        var harness = new MessageBusTestHarness(provider, new HarnessRecorder());

        // act
        var error = Assert.Throws<MessageBusTestHarnessException>(
            harness.On<OrderPlaced>);

        // assert
        Assert.Equal(
            "harness.On<PlayedConsumersTests.OrderPlaced>() is not supported on fixed: the "
            + "transport cannot add a receive endpoint to a running bus.\n"
            + "Run this test on a transport that does (in-memory, PostgreSQL).",
            error.Message);
    }

    public sealed record OrderPlaced(string OrderId);

    /// <summary>
    /// A runtime that sends every message type to a transport that cannot add a receive endpoint.
    /// </summary>
    public class FixedRuntime : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => targetMethod?.Name switch
            {
                nameof(IMessagingRuntime.GetMessageType) => null,
                nameof(IMessagingRuntime.GetSendEndpoint)
                    => new FixedEndpoint(new FixedTransport { Name = "fixed" }),
                _ => throw new NotSupportedException(targetMethod?.Name)
            };
    }

    private sealed class FixedEndpoint(MessagingTransport transport) : DispatchEndpoint(transport)
    {
        protected override void OnInitialize(
            IMessagingConfigurationContext context,
            DispatchEndpointConfiguration configuration)
        { }

        protected override void OnComplete(
            IMessagingConfigurationContext context,
            DispatchEndpointConfiguration configuration)
        { }

        protected override ValueTask DispatchAsync(IDispatchContext context) => default;
    }

    private sealed class FixedTransport : MessagingTransport
    {
        public override MessagingTopology Topology => null!;

        public override bool TryGetDispatchEndpoint(
            Uri address,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out DispatchEndpoint? endpoint)
        {
            endpoint = null;
            return false;
        }

        public override DispatchEndpointConfiguration? CreateEndpointConfiguration(
            IMessagingConfigurationContext context,
            OutboundRoute route) => null;

        public override DispatchEndpointConfiguration? CreateEndpointConfiguration(
            IMessagingConfigurationContext context,
            Uri address) => null;

        public override ReceiveEndpointConfiguration? CreateEndpointConfiguration(
            IMessagingConfigurationContext context,
            InboundRoute route) => null;

        protected override MessagingTransportConfiguration CreateConfiguration(
            IMessagingSetupContext context) => null!;

        protected override ReceiveEndpoint CreateReceiveEndpoint() => null!;

        protected override DispatchEndpoint CreateDispatchEndpoint() => null!;
    }
}
