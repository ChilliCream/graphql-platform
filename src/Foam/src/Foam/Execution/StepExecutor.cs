using System.ComponentModel;
using System.Diagnostics;

namespace Foam;

/// <inheritdoc />
public sealed class StepExecutor : IStepExecutor
{
    private readonly StepRuntime _runtime;
    private readonly IServiceProvider? _services;

    /// <summary>
    /// Creates an executor using the default runtime and optional services.
    /// </summary>
    public StepExecutor(IServiceProvider? services = null) : this(StepRuntime.Default, services) { }

    /// <summary>
    /// Creates an executor using the supplied runtime and optional services.
    /// </summary>
    public StepExecutor(StepRuntime runtime, IServiceProvider? services = null)
    {
        ArgumentNullException.ThrowIfNull(runtime);

        _runtime = runtime;
        _services = services;
    }

    /// <inheritdoc />
    [StackTraceHidden]
    public async ValueTask<Result<T>> ExecuteAsync<T>(IStep<T> step, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(step);

        return await _runtime
            .ExecuteAsync(step, _runtime.CreateContext(_services, cancellationToken))
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    [EditorBrowsable(EditorBrowsableState.Never)]
    [StackTraceHidden]
    public async ValueTask<TResult> ExecuteAsync<T, TResult>(
        ITypedStep<T, TResult> step,
        CancellationToken cancellationToken = default)
        where TResult : IStepResult<TResult, T>
        => TResult.From(await ExecuteAsync<T>(step, cancellationToken).ConfigureAwait(false));
}
