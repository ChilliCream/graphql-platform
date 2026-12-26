namespace Foam.Analyzers.Models;

/// <summary>
/// A variable that has <c>dynamic</c> in the type of the plan, in the type that C# gives it or in the value it matched.
/// </summary>
internal readonly record struct DynamicVariableInfo(int Declaration)
{
    /// <summary>
    /// The type of the plan is <c>dynamic</c> itself.
    /// </summary>
    public bool IsDynamic { get; init; }

    /// <summary>
    /// The type that a lambda gives its parameter, if the plan has <c>object</c> where C# has <c>dynamic</c> or the
    /// other way round. Both name the same type at run time, but C# binds a call with them differently.
    /// </summary>
    public string? ParameterType { get; init; }
}
