using System.ComponentModel;

namespace Foam;

/// <summary>
/// Runs an asynchronous plan from its receiver and execution context.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public delegate ValueTask<Result<TResult>> AsyncCompiledMethod<TRoot, TResult>(ref TRoot root, StepContext context);
