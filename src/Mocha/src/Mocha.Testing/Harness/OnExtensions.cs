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
}
