using Microsoft.Extensions.DependencyInjection;
using Mocha.Features;

namespace Mocha;

/// <summary>
/// Consumer adapter for <see cref="IEventRequestHandler{TRequest,TResponse}"/> handlers.
/// </summary>
/// <remarks>
/// Handles request messages and emits typed responses on the caller-provided response address.
/// Without this adapter, request handlers would execute but callers would not receive correlated
/// responses.
/// </remarks>
internal sealed class RequestConsumer<THandler, TRequest, TResponse> : Consumer, IFailureCheckConsumer
    where THandler : class, IEventRequestHandler<TRequest, TResponse>
    where TRequest : IEventRequest<TResponse>
{
    private RequestHandlerInvoker<TRequest, TResponse> _invoker = null!;

    public RequestConsumer() : base(typeof(THandler)) { }

    bool IFailureCheckConsumer.CanCheckResponse => _invoker.CanCheckResponse;

    protected override void Configure(IConsumerDescriptor descriptor)
    {
        descriptor
            .Name(typeof(THandler).Name)
            .AddRoute(r =>
                r.MessageType(typeof(TRequest)).ResponseType(typeof(TResponse)).Kind(InboundRouteKind.Request)
            );
    }

    protected override void OnAfterInitialize(IMessagingSetupContext context)
        => _invoker = new RequestHandlerInvoker<TRequest, TResponse>(context.Features.Get<FailureCheckFeature>());

    protected override async ValueTask ConsumeAsync(IConsumeContext context)
    {
        var handler = context.Services.GetRequiredService<THandler>();
        var message = context.GetMessage<TRequest>();
        var response = await _invoker.InvokeAsync(context, handler, message!).ConfigureAwait(false);

        // Copy request metadata (correlation/saga-related headers) onto the reply path.
        if (context.TryCreateResponseOptions(out var options))
        {
            var dispatcher = context.Services.GetRequiredService<IMessageBus>();

            await dispatcher
                .ReplyAsync((object)response!, options, context.CancellationToken)
                .ConfigureAwait(false);
        }
    }
}
