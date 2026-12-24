namespace Foam.Resilience.Tests;

internal sealed class ManualTimeProvider(Action<ManualTimeProvider>? timerCreated = null) : TimeProvider
{
    private readonly List<ManualTimer> _timers = [];
    private long _timestamp;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Volatile.Read(ref _timestamp);

    public int TimerCount
    {
        get
        {
            lock (_timers)
            {
                return _timers.Count;
            }
        }
    }

    public int PendingTimerCount
    {
        get
        {
            lock (_timers)
            {
                return _timers.Count(timer => !timer.IsDisposed);
            }
        }
    }

    public void Advance(TimeSpan elapsed)
    {
        ManualTimer[] due;
        lock (_timers)
        {
            _timestamp += elapsed.Ticks;
            due = _timers.Where(timer => timer.DueAt <= _timestamp).OrderBy(timer => timer.DueAt).ToArray();
        }

        foreach (var timer in due)
        {
            timer.Fire();
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (period != global::System.Threading.Timeout.InfiniteTimeSpan)
        {
            throw new NotSupportedException();
        }

        ManualTimer timer;
        lock (_timers)
        {
            timer = new ManualTimer(_timestamp + dueTime.Ticks, callback, state);
            _timers.Add(timer);
        }

        timerCreated?.Invoke(this);
        return timer;
    }

    private sealed class ManualTimer(long dueAt, TimerCallback callback, object? state) : ITimer
    {
        private int _isDisposed;

        public long DueAt { get; } = dueAt;

        public bool IsDisposed => Volatile.Read(ref _isDisposed) != 0;

        public void Fire()
        {
            if (Interlocked.Exchange(ref _isDisposed, 1) == 0)
            {
                callback(state);
            }
        }

        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

        public void Dispose() => Interlocked.Exchange(ref _isDisposed, 1);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
