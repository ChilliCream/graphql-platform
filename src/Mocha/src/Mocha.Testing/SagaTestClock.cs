namespace Mocha.Testing;

/// <summary>
/// A manually advanced UTC clock for isolated saga schedules. System timers remain independent.
/// </summary>
public sealed class SagaTestClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start.ToUniversalTime();

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => _now;

    internal void Advance(TimeSpan elapsed)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(elapsed, TimeSpan.Zero);
        _now = _now.Add(elapsed);
    }
}
