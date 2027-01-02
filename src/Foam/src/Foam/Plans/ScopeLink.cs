namespace Foam;

internal abstract class ScopeLink(ParameterNode variable, ScopeLink? outer)
{
    internal ParameterNode Variable { get; } = variable;

    internal ScopeLink? Outer { get; } = outer;
}
