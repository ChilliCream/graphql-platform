using Mocha.Middlewares;

namespace Mocha.Testing;

/// <summary>
/// A message that the bus gave up on and moved to an error queue.
/// </summary>
/// <typeparam name="T">The type that the list was read as.</typeparam>
/// <param name="Message">The object that the handler got.</param>
/// <param name="Envelope">A copy of the envelope of the message.</param>
/// <param name="Handler">
/// The type of the handler that the message failed for. For a saga it is the saga type.
/// </param>
/// <param name="Exception">The last exception.</param>
public sealed record DeadLettered<T>(
    T Message,
    MessageEnvelope Envelope,
    Type Handler,
    Exception Exception);
