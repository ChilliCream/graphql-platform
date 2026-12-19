namespace Mocha.Sagas;

/// <summary>Well-known keys for saga correlation and saved response metadata.</summary>
public static class SagaHeaders
{
    /// <summary>The identifier of the saga instance that sent a message.</summary>
    public const string SagaId = "saga-id";

    /// <summary>The original request correlation identifier saved on the state.</summary>
    public const string CorrelationId = "correlation-id";

    /// <summary>The original response address saved on the state.</summary>
    public const string ReplyAddress = "saga-reply-address";
}

internal static class SagaContextData
{
    public static ContextDataKey<string> SagaId { get; } = new(SagaHeaders.SagaId);

    public static ContextDataKey<string?> CorrelationId { get; } = new(SagaHeaders.CorrelationId);

    public static ContextDataKey<string?> ReplyAddress { get; } = new(SagaHeaders.ReplyAddress);

    public static ContextDataKey<string?> ReplyConversationId { get; } = new("saga-reply-conversation-id");

    public static ContextDataKey<string?> ReplyCausationId { get; } = new("saga-reply-causation-id");
}
