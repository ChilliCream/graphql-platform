namespace Foam.Resilience;

/// <summary>
/// A cooperative deadline expired and the operation acknowledged cancellation.
/// </summary>
public sealed record TimedOut(TimeSpan Timeout);
