using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;

namespace Mocha.Testing.Tests.Harness;

public sealed class OutgoingListTests
{
    [Fact]
    public void Outgoing_Should_KeepTheOrderOfTheSends_When_ALaterSendReturnsFirst()
    {
        // arrange
        var recorder = new HarnessRecorder();
        var first = new object();
        var second = new object();
        recorder.Record(Publish(MessageDeliveryKind.TransportSending, first, "o1"));
        recorder.Record(Publish(MessageDeliveryKind.TransportSending, second, "o2"));
        recorder.Record(Publish(MessageDeliveryKind.TransportSent, second, "o2"));
        recorder.Record(Publish(MessageDeliveryKind.TransportSent, first, "o1"));

        // act
        var published = recorder.Outgoing(OutgoingKind.Published, "harness.Published");

        // assert
        Assert.Equal(
            [new OrderPlaced("o1"), new OrderPlaced("o2")],
            published.Select(m => m.Message));
    }

    [Fact]
    public void Lists_Should_Throw_When_ATransportDoesNotReportQueueDeliveries()
    {
        // arrange
        using var provider = new ServiceCollection()
            .AddSingleton(DispatchProxy.Create<IMessagingRuntime, UncountedRuntime>())
            .BuildServiceProvider();
        var harness = new MessageBusTestHarness(provider);
        (string Call, Func<object> Read)[] lists =
        [
            (
                "harness.Published<OutgoingListTests.Wrapper<OrderPlaced>>",
                harness.Published<Wrapper<OrderPlaced>>
            ),
            ("harness.Sent<OrderPlaced>", harness.Sent<OrderPlaced>),
            ("harness.Requested<OrderPlaced>", harness.Requested<OrderPlaced>),
            ("harness.Scheduled<OrderPlaced>", harness.Scheduled<OrderPlaced>),
            ("harness.Replied<OrderPlaced>", harness.Replied<OrderPlaced>),
            ("harness.Published", harness.Published),
            ("harness.Sent", harness.Sent),
            ("harness.Requested", harness.Requested),
            ("harness.Scheduled", harness.Scheduled),
            ("harness.Replied", harness.Replied)
        ];

        // act
        var messages = lists
            .Select(l => Assert.Throws<MessageBusTestHarnessException>(l.Read).Message)
            .ToArray();

        // assert
        Assert.Equal(
            lists.Select(
                l => $"{l.Call} is not supported on uncounted: "
                    + "the transport does not report its queue deliveries.\n"
                    + "Run this test on a transport that does (in-memory, PostgreSQL)."),
            messages);
    }

    private static HarnessEvent Publish(MessageDeliveryKind kind, object send, string orderId)
        => new()
        {
            Stage = HarnessStage.Delivery,
            Delivery = kind,
            Work = send,
            MessageId = orderId,
            Envelope = new MessageEnvelope { MessageId = orderId },
            Origin = new MessageOrigin(new OrderPlaced(orderId), MessageKind.Publish, false, false)
        };

    public sealed record Wrapper<T>(T Value);

    /// <summary>
    /// A runtime that has one transport without queue delivery reports and nothing else.
    /// </summary>
    public class UncountedRuntime : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => targetMethod?.Name == $"get_{nameof(IMessagingRuntime.Transports)}"
                ? ImmutableArray.Create<MessagingTransport>(
                    new UncountedTransport { Name = "uncounted" })
                : throw new NotSupportedException(targetMethod?.Name);
    }

    private sealed class UncountedTransport : MessagingTransport
    {
        public override MessagingTopology Topology => null!;

        public override bool TryGetDispatchEndpoint(
            Uri address,
            [NotNullWhen(true)] out DispatchEndpoint? endpoint)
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
