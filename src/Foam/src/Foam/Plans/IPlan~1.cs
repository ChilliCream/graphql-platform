using System.ComponentModel;

namespace Foam;

/// <summary>
/// The executable plan of a step that produces <typeparamref name="T"/>.
/// </summary>
public interface IPlan<T>
{
    /// <summary>
    /// Executes this plan for the supplied step and context using the runtime.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    ValueTask<Result<T>> ExecuteAsync(StepRuntime runtime, IStep<T> step, StepContext context);
}

internal interface IExecutablePlan<T>
{
    bool IsRunByStepEntry { get; }

    bool HasSynchronousEntry { get; }

    bool TryExecutePreparedAsync(
        IStep<T> step,
        StepContext context,
        bool admitted,
        bool isEntry,
        SourceLocation? location,
        out ValueTask<Result<T>> result);

    ValueTask<Result<T>> ExecuteAdmittedAsync(IStep<T> step, StepContext context);

    ValueTask<Result<T>> RunAsync(IStep<T> step, StepContext context);
}
