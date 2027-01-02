namespace Foam;

/// <summary>
/// Invokes a generated leaf's authored operation in its execution context.
/// </summary>
public delegate TResult LeafOperation<TRoot, TResult>(ref TRoot root, StepContext context);
