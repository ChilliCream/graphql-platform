namespace Foam;

/// <summary>
/// Evaluates an expression against the root and the current lexical scope.
/// </summary>
public delegate TValue ScopeFunction<TRoot, TValue>(ref TRoot root, Scope scope);
