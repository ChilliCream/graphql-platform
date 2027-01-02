using Microsoft.Extensions.DependencyInjection;

namespace Mocha;

/// <summary>
/// Consumer adapter for <see cref="IEventRequestHandler{TRequest,TResponse}"/> handlers.
/// </summary>
/// <remarks>
/// The consumer stores the handler's response, and the reply middleware sends it to the caller's response address.
/// </remarks>
internal sealed class RequestConsumer<THandler, TRequest, TResponse> : Consumer
    where THandler : class, IEventRequestHandler<TRequest, TResponse>
    where TRequest : IEventRequest<TResponse>
{
    public RequestConsumer() : base(typeof(THandler)) { }

    protected override void Configure(IConsumerDescriptor descriptor)
    {
        descriptor
            .Name(typeof(THandler).Name)
            .AddRoute(r =>
                r.MessageType(typeof(TRequest)).ResponseType(typeof(TResponse)).Kind(InboundRouteKind.Request)
            );
    }

    protected override async ValueTask ConsumeAsync(IConsumeContext context)
    {
        var handler = context.Services.GetRequiredService<THandler>();
        var request = context.GetMessage<TRequest>();
        var response = await handler.HandleAsync(request!, context.CancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            throw ThrowHelper.ResponseIsNull();
        }

        context.Features.GetOrSet<RequestResponseFeature>().Response = response;
    }
}
