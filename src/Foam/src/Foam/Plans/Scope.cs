namespace Foam;

/// <summary>
/// Provides access to the variable bindings visible to a running plan node.
/// The default scope has no bindings.
/// </summary>
public readonly struct Scope
{
    private readonly ScopeLink? _head;

    private Scope(ScopeLink head) => _head = head;

    /// <summary>
    /// Returns the innermost value bound to the specified variable instance.
    /// </summary>
    /// <exception cref="InvalidOperationException">The variable is not bound in this scope.</exception>
    public T Get<T>(ParameterNode<T> variable)
    {
        ArgumentNullException.ThrowIfNull(variable);

        for (var link = _head; link is not null; link = link.Outer)
        {
            if (ReferenceEquals(link.Variable, variable))
            {
                return ((ScopeLink<T>)link).Value;
            }
        }

        throw ThrowHelper.UnboundVariable(variable);
    }

    internal Scope Bind<T>(ParameterNode<T> variable, T value) => new(new ScopeLink<T>(variable, value, _head));
}
