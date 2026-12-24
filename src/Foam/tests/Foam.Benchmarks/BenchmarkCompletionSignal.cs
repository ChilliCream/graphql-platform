using System.Threading.Tasks.Sources;

namespace Foam.Benchmarks;

internal sealed class BenchmarkCompletionSignal : IValueTaskSource
{
    private ManualResetValueTaskSourceCore<bool> _completion;
    private bool _isPaused;

    internal bool IsAwaited { get; private set; }

    internal void Pause()
    {
        _completion.Reset();
        IsAwaited = false;
        _isPaused = true;
    }

    internal void Resume()
    {
        if (!IsAwaited)
        {
            throw new InvalidOperationException("The asynchronous call must suspend before signaling completion.");
        }

        _isPaused = false;
        _completion.SetResult(true);
    }

    internal ValueTask WaitAsync() => _isPaused ? new(this, _completion.Version) : ValueTask.CompletedTask;

    void IValueTaskSource.GetResult(short token) => _completion.GetResult(token);

    ValueTaskSourceStatus IValueTaskSource.GetStatus(short token) => _completion.GetStatus(token);

    void IValueTaskSource.OnCompleted(
        Action<object?> continuation,
        object? state,
        short token,
        ValueTaskSourceOnCompletedFlags flags)
    {
        _completion.OnCompleted(continuation, state, token, flags);
        IsAwaited = true;
    }
}
