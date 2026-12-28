using Mocha.Features;

namespace Mocha;

/// <summary>
/// Invokes a request handler and undoes its changes when a failure check rejects the response.
/// </summary>
internal sealed class RequestHandlerInvoker<TRequest, TResponse>(FailureCheckFeature? failureChecks)
    where TRequest : IEventRequest<TResponse>
{
    private readonly FailureCheckFeature? _failureChecks =
        failureChecks?.CanApply(typeof(TResponse)) == true ? failureChecks : null;

    internal bool CanCheckResponse => _failureChecks is not null;

    internal async ValueTask<TResponse> InvokeAsync(
        IConsumeContext context,
        IEventRequestHandler<TRequest, TResponse> handler,
        TRequest request)
    {
        var savepoint = CanCheckResponse ? context.Features.Get<IConsumerSavepoint>() : null;
        if (savepoint is not null)
        {
            await savepoint.CreateAsync(context.CancellationToken).ConfigureAwait(false);
        }

        var response = await handler.HandleAsync(request, context.CancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            throw ThrowHelper.ResponseIsNull();
        }

        if (savepoint is not null && _failureChecks!.IsFailure(response))
        {
            // The reply is sent after this, so the rollback does not undo it.
            await savepoint.RollbackAsync(context.CancellationToken).ConfigureAwait(false);
        }

        return response;
    }
}
