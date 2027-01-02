namespace Mocha.Testing;

/// <summary>
/// Says what the harness does with a message of <see cref="MessageBusTestHarness.On{TMessage}"/>.
/// </summary>
/// <remarks>
/// The answer holds until <see cref="MessageBusTestHarness.ResetAsync"/>, and a later answer for
/// the same message type replaces it for the messages that arrive after it. The first answer for a
/// message type returns once the harness receives messages of that type.
/// </remarks>
public static class OnExtensions
{
    /// <summary>
    /// The harness answers every request of this type with the given reply.
    /// </summary>
    /// <param name="on">The request type that the harness handles.</param>
    /// <param name="reply">The reply to every request.</param>
    public static void Reply<TRequest, TResponse>(
        this IOn<TRequest, IEventRequest<TResponse>> on,
        TResponse reply)
    {
        ArgumentNullException.ThrowIfNull(on);
        ArgumentNullException.ThrowIfNull(reply);

        var request = (On<TRequest>)(object)on;
        request.Harness.Play(
            typeof(TRequest),
            async context => await context.TryReplyAsync(reply).ConfigureAwait(false));
    }

    /// <summary>
    /// The harness answers every request of this type with what the function returns for it. A
    /// function that throws fails the request.
    /// </summary>
    /// <param name="on">The request type that the harness handles.</param>
    /// <param name="reply">Returns the reply to a request.</param>
    public static void Reply<TRequest, TResponse>(
        this IOn<TRequest, IEventRequest<TResponse>> on,
        Func<TRequest, TResponse> reply)
    {
        ArgumentNullException.ThrowIfNull(on);
        ArgumentNullException.ThrowIfNull(reply);

        var request = (On<TRequest>)(object)on;
        request.Harness.Play(
            typeof(TRequest),
            async context => await context
                .TryReplyAsync(reply(context.GetMessage<TRequest>()!)!)
                .ConfigureAwait(false));
    }

    /// <summary>
    /// The harness fails every message of this type with the given exception, without a retry or
    /// an error queue. The caller of a request gets a
    /// <see cref="Events.RemoteErrorException"/>.
    /// </summary>
    /// <param name="on">The message type that the harness handles.</param>
    /// <param name="exception">The failure of every message.</param>
    public static void Fail<TMessage>(this On<TMessage> on, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(on);
        ArgumentNullException.ThrowIfNull(exception);

        on.Harness.Play(typeof(TMessage), _ => ValueTask.FromException(exception));
    }

    /// <summary>
    /// The harness takes every request of this type and never answers, so its caller waits until
    /// its timeout or cancellation.
    /// </summary>
    /// <remarks>
    /// On a test clock, a handler of the host that waits for such a request does not keep the host
    /// busy until the request times out or the handler cancels it. A batch handler stays busy.
    /// A handler that goes on without awaiting the request, or stops waiting without cancelling
    /// it, does not keep the host busy before the request times out.
    /// </remarks>
    /// <param name="on">The request type that the harness handles.</param>
    public static void NeverReply<TRequest>(this IOn<TRequest, IEventRequest> on)
    {
        ArgumentNullException.ThrowIfNull(on);

        var request = (On<TRequest>)(object)on;
        request.Harness.PlayWithoutReply(typeof(TRequest));
    }

    /// <summary>
    /// The harness acknowledges every request of this type, which declares no response type.
    /// </summary>
    /// <param name="on">The request type that the harness handles.</param>
    /// <exception cref="MessageBusTestHarnessException">
    /// The request type declares a response type.
    /// </exception>
    public static void Acknowledge<TRequest>(this IOn<TRequest, IEventRequest> on)
    {
        ArgumentNullException.ThrowIfNull(on);

        var declared = Array.Find(
            typeof(TRequest).GetInterfaces(),
            i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEventRequest<>));

        if (declared is not null)
        {
            throw ThrowHelper.AcknowledgedRequestWithResponse(
                MessageTypeName.Format(typeof(TRequest)),
                MessageTypeName.Format(declared.GenericTypeArguments[0]));
        }

        var request = (On<TRequest>)(object)on;
        request.Harness.Play(
            typeof(TRequest),
            static async context => await context.TryAcknowledgeAsync().ConfigureAwait(false));
    }
}
