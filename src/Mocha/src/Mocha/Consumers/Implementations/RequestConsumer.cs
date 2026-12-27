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
internal sealed class RequestConsumer<THandler, TRequest, TResponse> : Consumer
    where THandler : class, IEventRequestHandler<TRequest, TResponse>
    where TRequest : IEventRequest<TResponse>
{
    private FailureCheckFeature? _failureChecks;

    public RequestConsumer() : base(typeof(THandler)) { }

    protected override void Configure(IConsumerDescriptor descriptor)
    {
        descriptor
            .Name(typeof(THandler).Name)
            .AddRoute(r =>
                r.MessageType(typeof(TRequest)).ResponseType(typeof(TResponse)).Kind(InboundRouteKind.Request)
            );
    }

    protected override void OnAfterInitialize(IMessagingSetupContext context)
        => _failureChecks = context.Features.Get<FailureCheckFeature>();

    protected override async ValueTask ConsumeAsync(IConsumeContext context)
    {
        var handler = context.Services.GetRequiredService<THandler>();

        var message = context.GetMessage<TRequest>();
        var savepoint = _failureChecks is null ? null : context.Features.Get<IConsumerSavepoint>();
        if (savepoint is not null)
        {
            await savepoint.CreateAsync(context.CancellationToken).ConfigureAwait(false);
        }

        var response = await handler
            .HandleAsync(message!, context.CancellationToken)
            .ConfigureAwait(false);

        // Request contracts require a response message; null would break caller expectations.
        if (response is null)
        {
            throw ThrowHelper.ResponseIsNull();
        }

        // Roll back before sending the reply so the reply is not undone with the handler's messages.
        if (savepoint is not null && _failureChecks!.IsFailure(response))
        {
            await savepoint.RollbackAsync(context.CancellationToken).ConfigureAwait(false);
        }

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
