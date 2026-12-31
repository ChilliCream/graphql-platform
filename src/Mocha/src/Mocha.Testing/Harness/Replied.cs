using Mocha.Middlewares;

namespace Mocha.Testing;

/// <summary>
/// A reply that the application gave to a request and that left the host.
/// </summary>
/// <typeparam name="T">The type that the list was read as.</typeparam>
/// <param name="Message">The object that the application replied with.</param>
/// <param name="Envelope">A copy of the envelope of the reply.</param>
public sealed record Replied<T>(T Message, MessageEnvelope Envelope);
