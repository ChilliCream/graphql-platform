namespace Mocha;

/// <summary>
/// Holds the middleware that every request consumer adds inside its reply middleware, around the handler.
/// </summary>
internal sealed class RequestConsumerMiddlewareFeature
{
    public List<ConsumerMiddlewareConfiguration> Middlewares { get; } = [];
}
