namespace Mocha;

/// <summary>
/// Limits the records of one endpoint that are dead-lettered in a row without a successful one, so that
/// an outage does not move a whole stream into the error topic.
/// </summary>
internal sealed class StreamBrake
{
    public const int Limit = 10;

    private readonly Lock _lock = new();
    private int _deadLettered;

    /// <summary>
    /// Takes one of the dead letters that are allowed without a success in between.
    /// </summary>
    /// <param name="engaged">Whether this one was the last, so that the brake is on from now.</param>
    /// <returns><c>false</c> while the brake is on.</returns>
    public bool TryTake(out bool engaged)
    {
        lock (_lock)
        {
            engaged = false;

            if (_deadLettered == Limit)
            {
                return false;
            }

            engaged = ++_deadLettered == Limit;
            return true;
        }
    }

    /// <summary>
    /// Counts from zero again, after a record succeeded.
    /// </summary>
    /// <returns>Whether the brake was on.</returns>
    public bool Reset()
    {
        // Almost every success finds nothing to reset.
        if (Volatile.Read(ref _deadLettered) == 0)
        {
            return false;
        }

        lock (_lock)
        {
            var wasEngaged = _deadLettered == Limit;
            _deadLettered = 0;

            return wasEngaged;
        }
    }
}
