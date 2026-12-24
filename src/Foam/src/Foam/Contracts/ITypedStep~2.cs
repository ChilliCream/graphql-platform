using System.ComponentModel;

namespace Foam;

/// <summary>
/// A step with a step-specific execution result.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface ITypedStep<T, TResult> : IStep<T> where TResult : IStepResult<TResult, T>;
