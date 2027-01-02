using Mocha.Middlewares;

namespace Mocha.Testing;

/// <summary>
/// A request that the application sent and that left the host.
/// </summary>
/// <typeparam name="T">The type that the list was read as.</typeparam>
/// <param name="Message">The object that the application passed to the bus.</param>
/// <param name="Envelope">A copy of the envelope of the request.</param>
public sealed record Requested<T>(T Message, MessageEnvelope Envelope);
