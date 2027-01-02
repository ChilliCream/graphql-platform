using Mocha.Middlewares;

namespace Mocha.Testing;

/// <summary>
/// An attempt of a handler that succeeded as a whole, including the middleware around the handler.
/// </summary>
/// <typeparam name="T">The type that the list was read as.</typeparam>
/// <param name="Message">The object that the handler got.</param>
/// <param name="Envelope">A copy of the envelope of the message.</param>
/// <param name="Handler">The type of the handler. For a saga it is the saga type.</param>
/// <param name="Attempt">
/// The number of the attempt, counted from 1 across retries and redeliveries.
/// </param>
public sealed record Consumed<T>(T Message, MessageEnvelope Envelope, Type Handler, int Attempt)
{
    internal RecordedDelivery Recorded { get; init; }
}
