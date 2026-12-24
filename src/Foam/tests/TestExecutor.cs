using System.Diagnostics;

namespace Foam;

internal static class TestExecutor
{
    // Hidden so frame tests see the same trace as a caller of StepExecutor.
    [StackTraceHidden]
    public static ValueTask<Result<T>> ExecuteAsync<T>(
        IStep<T> step,
        IServiceProvider? services = null,
        CancellationToken cancellationToken = default)
        => new StepExecutor(services).ExecuteAsync(step, cancellationToken);
}
