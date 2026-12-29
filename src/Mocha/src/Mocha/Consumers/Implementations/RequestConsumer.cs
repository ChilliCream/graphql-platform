using Microsoft.Extensions.DependencyInjection;

namespace Mocha;

/// <summary>
/// Consumer adapter for <see cref="IEventRequestHandler{TRequest,TResponse}"/> handlers.
/// </summary>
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

    // Added after the user's configuration, so handler middleware wraps both the handler and the reply.
    protected override void OnAfterInitialize(IMessagingSetupContext context)
        => Configuration!.ConsumerMiddlewares.Add(RequestReplyMiddleware.Create());

    protected override async ValueTask ConsumeAsync(IConsumeContext context)
    {
        var handler = context.Services.GetRequiredService<THandler>();
        var request = context.GetMessage<TRequest>();
        var response = await handler.HandleAsync(request!, context.CancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            throw ThrowHelper.ResponseIsNull();
        }

        context.Features.Set(new RequestResponseFeature(response));
    }
}
