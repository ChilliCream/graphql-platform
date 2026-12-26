using Mocha.Middlewares;

namespace Mocha;

/// <summary>
/// Writes the partition key of a message to the dispatch headers. It runs before serialization, so the
/// key is part of the envelope that the outbox and the scheduler store.
/// </summary>
internal sealed class DispatchPartitionKeyMiddleware
{
    private static readonly DispatchPartitionKeyMiddleware s_instance = new();

    public ValueTask InvokeAsync(IDispatchContext context, DispatchDelegate next)
    {
        if (context.MessageType is not null
            && context.Message is not null
            && context.MessageType.Features.TryGet<PartitionKeyExtractor>(out var extractor)
            && extractor.Extract(context.Message) is { } partitionKey)
        {
            context.Headers.Set(MessageHeaders.PartitionKey, partitionKey);
        }

        return next(context);
    }

    public static DispatchMiddlewareConfiguration Create()
        => new(static (_, next) => context => s_instance.InvokeAsync(context, next), "PartitionKey");
}
