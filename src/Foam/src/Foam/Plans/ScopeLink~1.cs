namespace Foam;

internal sealed class ScopeLink<T>(ParameterNode<T> variable, T value, ScopeLink? outer) : ScopeLink(variable, outer)
{
    internal T Value { get; } = value;
}
