namespace Foam.Analyzers.Models;

/// <summary>
/// Describes a scalar read or projection that can supply condition evidence.
/// </summary>
internal sealed record ValueExpressionInfo(ValueReference? Binding, FlowTypeInfo? Type, bool? PreservesIdentity);
