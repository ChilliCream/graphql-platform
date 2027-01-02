namespace Foam;

/// <summary>
/// Builds a step from the root and the current lexical scope.
/// </summary>
public delegate TStep StepFactory<TRoot, TStep>(ref TRoot root, Scope scope);
