using Mocha.Features;

namespace Mocha.Testing;

/// <summary>
/// The consumer that the harness adds to the bus to handle one message type in place of another
/// service.
/// </summary>
internal sealed class PlayedConsumer(Type messageType, Func<IConsumeContext, ValueTask> answer)
    : Consumer(typeof(PlayedConsumer))
{
    private volatile Func<IConsumeContext, ValueTask> _answer = answer;

    /// <summary>
    /// What happens to a message. It is read when the message arrives.
    /// </summary>
    public Func<IConsumeContext, ValueTask> Answer
    {
        set => _answer = value;
    }

    /// <summary>
    /// Configures the receive endpoint of the consumer. The other service answers every message
    /// once, so the endpoint has no retry, error queue or circuit breaker.
    /// </summary>
    public static void Configure(ReceiveEndpointConfiguration configuration)
    {
        configuration.Features.Set(new PlayedEndpointFeature());
        configuration.Features.Set(new ExceptionPolicyFeature());
        configuration.Features
            .GetOrSet<CircuitBreakerFeature>()
            .Configure(options => options.Enabled = false);
        configuration.Features.Set(new ReceiveFaultEndpointFeature { IsDisabled = true });
        configuration.Features.Set(new ReceiveSkippedEndpointFeature { IsDisabled = true });
    }

    protected override void Configure(IConsumerDescriptor descriptor)
    {
        var kind = typeof(IEventRequest).IsAssignableFrom(messageType)
            ? InboundRouteKind.Request
            : InboundRouteKind.Send;

        descriptor.Name($"harness.On<{MessageTypeName.Format(messageType)}>()");
        descriptor.AddRoute(r => r.MessageType(messageType).Kind(kind));
    }

    protected override ValueTask ConsumeAsync(IConsumeContext context) => _answer(context);
}

/// <summary>
/// Marks the receive endpoint of a <see cref="PlayedConsumer"/>.
/// </summary>
internal sealed class PlayedEndpointFeature;
