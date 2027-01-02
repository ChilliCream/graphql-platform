namespace Foam.Analyzers.Models;

/// <summary>
/// The type that C# gives a lambda parameter, if it contains <c>object</c> or <c>dynamic</c>. The parameter can have
/// one of them where the value that it takes has the other.
/// </summary>
internal sealed record ParameterTypeInfo(string Name, FlowTypeInfo? Type)
{
    public bool ContainsDynamic { get; init; }
}
