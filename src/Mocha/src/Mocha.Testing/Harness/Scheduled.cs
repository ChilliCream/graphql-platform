using Mocha.Middlewares;

namespace Mocha.Testing;

/// <summary>
/// A message that the application scheduled for a later delivery.
/// </summary>
/// <typeparam name="T">The type that the list was read as.</typeparam>
/// <param name="Message">The object that the application passed to the bus.</param>
/// <param name="Envelope">A copy of the envelope of the message.</param>
/// <param name="ScheduledTime">The time that the message is due.</param>
public sealed record Scheduled<T>(
    T Message,
    MessageEnvelope Envelope,
    DateTimeOffset ScheduledTime);
