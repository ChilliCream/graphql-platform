using Foam.Analyzers.Models;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Object identity represents a binding, so aliases share evidence and new projections do not.
/// </summary>
internal sealed class FlowValue(
    string? type,
    bool child = false,
    FlowTypeInfo? valueType = null,
    FlowValue? identity = null)
{
    public string? Type { get; } = type;

    public bool IsChild { get; } = child;

    public bool HasUnknownFacts { get; init; }

    /// <summary>
    /// The type is the declared result of a non-generic step. Other types can come from an expression that the input
    /// compilation binds to another method.
    /// </summary>
    public bool HasDeclaredType { get; init; }

    public FlowTypeInfo? StaticType { get; } = valueType;

    public FlowValue Identity => identity ?? this;

    public FlowValue[]? TupleItems { get; init; }

    public FlowValue WithType(FlowTypeInfo view, bool preservesIdentity)
        => new(view.DisplayName, preservesIdentity && IsChild, view, preservesIdentity ? Identity : null)
        {
            HasUnknownFacts = preservesIdentity && HasUnknownFacts
        };

    /// <summary>
    /// The value as a lambda parameter that differs from it in dynamic only.
    /// </summary>
    public FlowValue WithParameterType(ParameterTypeInfo parameter)
        => new(parameter.Name, IsChild, parameter.Type, Identity) { HasUnknownFacts = HasUnknownFacts };

    public FlowValue Replace() => new(Type, valueType: StaticType);
}
