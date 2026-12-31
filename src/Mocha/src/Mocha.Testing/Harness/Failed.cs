using Mocha.Middlewares;

namespace Mocha.Testing;

/// <summary>
/// An attempt of a handler that failed, or whose failure a middleware swallowed.
/// </summary>
/// <typeparam name="T">The type that the list was read as.</typeparam>
/// <param name="Message">
/// The object that the handler got, or the envelope of a message that cannot be deserialized.
/// </param>
/// <param name="Envelope">A copy of the envelope of the message.</param>
/// <param name="Handler">The type of the handler. For a saga it is the saga type.</param>
/// <param name="Attempt">
/// The number of the attempt, counted from 1 across retries and redeliveries.
/// </param>
/// <param name="Exception">The exception that the attempt or the handler threw.</param>
public sealed record Failed<T>(
    T Message,
    MessageEnvelope Envelope,
    Type Handler,
    int Attempt,
    Exception Exception);
