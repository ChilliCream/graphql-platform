using Mocha.Middlewares;

namespace Mocha.Testing;

/// <summary>
/// A message that reached the host and matched no handler.
/// </summary>
/// <typeparam name="T">The type that the list was read as.</typeparam>
/// <param name="Message">
/// The message, or the envelope of a message that cannot be deserialized.
/// </param>
/// <param name="Envelope">A copy of the envelope of the message.</param>
public sealed record Skipped<T>(T Message, MessageEnvelope Envelope);
