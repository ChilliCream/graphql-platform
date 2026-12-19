using Mocha.Middlewares;

namespace Mocha.Testing;

/// <summary>Metadata for an incoming message delivered directly to a consumer or saga.</summary>
public sealed record MessageInput
{
    /// <summary>The wire kind. The default input is a publication.</summary>
    public string Kind { get; init; } = MessageKind.Publish;

    /// <summary>A new identifier is assigned when omitted.</summary>
    public string? MessageId { get; init; }
    public string? CorrelationId { get; init; }
    public string? ConversationId { get; init; }
    public string? CausationId { get; init; }
    public Uri? ResponseAddress { get; init; }
    public Uri? SourceAddress { get; init; }
    public Uri? DestinationAddress { get; init; }
    public Uri? FaultAddress { get; init; }
    public DateTimeOffset? DeliverBy { get; init; }
    public IReadOnlyDictionary<string, object?>? Headers { get; init; }

    internal ReceiveContext CreateContext(
        IServiceProvider services,
        ReceiveEndpoint endpoint,
        IMessagingRuntime runtime,
        object message,
        CancellationToken cancellationToken)
    {
        var context = new ReceiveContext();
        context.Initialize(services, endpoint, runtime, cancellationToken);
        context.MessageType = runtime.GetMessageType(message.GetType());
        context.Features.GetOrSet<MessageParsingFeature>().Message = message;
        context.MessageId = MessageId ?? Guid.NewGuid().ToString("D");
        context.CorrelationId = CorrelationId;
        context.ConversationId = ConversationId;
        context.CausationId = CausationId;
        context.ResponseAddress = ResponseAddress;
        context.SourceAddress = SourceAddress;
        context.DestinationAddress = DestinationAddress;
        context.FaultAddress = FaultAddress;
        context.DeliverBy = DeliverBy;
        if (Headers is not null)
        {
            foreach (var (key, value) in Headers)
            {
                context.Headers.Set(key, value);
            }
        }

        context.Headers.SetMessageKind(Kind);
        return context;
    }
}
