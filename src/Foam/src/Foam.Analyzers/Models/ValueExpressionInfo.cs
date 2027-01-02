using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

/// <summary>
/// Describes a scalar read or projection that can supply condition evidence.
/// </summary>
internal sealed record ValueExpressionInfo(ValueReference? Binding, FlowTypeInfo? Type, bool? PreservesIdentity)
{
    /// <summary>
    /// A pattern such as <c>{ }</c> matched the value, so the type of the value loses its <c>?</c>.
    /// </summary>
    public bool ExcludesNull { get; init; }

    public EquatableArray<ValueExpressionInfo> TupleItems { get; init; }
}
