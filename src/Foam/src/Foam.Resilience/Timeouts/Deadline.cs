namespace Foam.Resilience;

internal sealed class Deadline(
    TimeProvider clock,
    long startedAt,
    TimeSpan duration,
    Deadline? enclosing,
    CancellationToken enteringToken) : IAsyncDisposable
{
    private readonly CancellationToken _callerToken = enclosing?._callerToken ?? enteringToken;
    private CancellationTokenSource? _timer;
    private CancellationTokenSource? _linkedSource;
    private Task? _cancellationCallbacks;

    public TimeProvider Clock => clock;

    public CancellationToken Token { get; private set; }

    public bool IsDueBy(long timestamp, TimeSpan otherDuration)
        => duration - clock.GetElapsedTime(startedAt, timestamp) <= otherDuration;

    public void Start()
    {
        var remaining = duration - clock.GetElapsedTime(startedAt);
        _timer = new CancellationTokenSource(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, clock);
        if (enteringToken.CanBeCanceled)
        {
            _linkedSource = CancellationTokenSource.CreateLinkedTokenSource(enteringToken, _timer.Token);
        }

        Token = (_linkedSource ?? _timer).Token;
    }

    public CancellationToken PrepareBodyToken()
    {
        if (_callerToken.IsCancellationRequested)
        {
            RequestCancellation();
        }

        return Token;
    }

    public TimedOut AcknowledgeCancellation()
    {
        if (_callerToken.IsCancellationRequested)
        {
            enclosing?.RequestCancellation();
            enteringToken.ThrowIfCancellationRequested();
        }

        return new TimedOut(duration);
    }

    private void RequestCancellation()
    {
        var source = _linkedSource!;
        lock (source)
        {
            if (!source.IsCancellationRequested)
            {
                // The caller can be canceled before its linked callbacks run.
                _cancellationCallbacks = source.CancelAsync();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_cancellationCallbacks is { } callbacks)
            {
                await callbacks.ConfigureAwait(false);
            }
        }
        finally
        {
            _linkedSource?.Dispose();
            _timer?.Dispose();
        }
    }

    internal readonly record struct Lease(Deadline ActiveDeadline, bool OwnsDeadline) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            return OwnsDeadline ? ActiveDeadline.DisposeAsync() : ValueTask.CompletedTask;
        }
    }
}
