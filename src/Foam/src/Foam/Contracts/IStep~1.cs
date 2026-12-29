using System.ComponentModel;
using System.Diagnostics;

namespace Foam;

/// <summary>
/// Identifies a step independently of its result type.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IStep;

/// <summary>
/// A deferred computation that produces a value of type
/// <typeparamref name="T" />
/// on success.
/// </summary>
public interface IStep<T> : IStep, IRunnable<T, Never>
{
    /// <summary>
    /// The plan the runtime executes for this step.
    /// </summary>
    IPlan<T> Plan { get; }

    /// <summary>
    /// Executes this computation once in the supplied context. The default runs <see cref="Plan"/> through the
    /// runtime of the context. A step whose plan is marked
    /// <see cref="Plan{TRoot, TResult}.IsRunByStepEntry"/> implements this member itself.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The step relies on the default and its plan is marked as run by the step's own entry.
    /// </exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [StackTraceHidden]
    ValueTask<Result<T>> RunAsync(StepContext context) => context.Runtime.RunStepPlanAsync(this, context);
}
