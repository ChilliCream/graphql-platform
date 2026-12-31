using Mocha.Middlewares;

namespace Mocha.Testing;

/// <summary>
/// A message that the application published and that left the host.
/// </summary>
/// <typeparam name="T">The type that the list was read as.</typeparam>
/// <param name="Message">The object that the application passed to the bus.</param>
/// <param name="Envelope">A copy of the envelope of the message.</param>
/// <param name="ViaOutbox">Whether the message left through the outbox.</param>
public sealed record Published<T>(T Message, MessageEnvelope Envelope, bool ViaOutbox);
