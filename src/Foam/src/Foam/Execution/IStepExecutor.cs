using System.ComponentModel;

namespace Foam;

/// <summary>
/// Executes steps using the services of the current scope.
/// </summary>
public interface IStepExecutor
{
    /// <summary>
    /// Executes a step and returns its result.
    /// </summary>
    ValueTask<Result<T>> ExecuteAsync<T>(IStep<T> step, CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes a step and returns its step-specific result.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    ValueTask<TResult> ExecuteAsync<T, TResult>(
        ITypedStep<T, TResult> step,
        CancellationToken cancellationToken = default)
        where TResult : IStepResult<TResult, T>;
}
