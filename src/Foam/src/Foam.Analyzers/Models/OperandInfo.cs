using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

/// <summary>
/// What lowering reads from an authored expression or block. Spans are relative to the method start.
/// </summary>
internal sealed record OperandInfo(TextSpan Span, OperandFlags Flags)
{
    // A projection lists the unqualified names it does not declare itself. Any other operand
    // lists every name that is not the member name of a member access.
    public EquatableArray<string> Names { get; init; }

    public EquatableArray<OperandDeclarationInfo> Declarations { get; init; }

    // The identifiers Names leaves out, such as member names. A null fact counts them too.
    public EquatableArray<string> OtherNames { get; init; }

    public bool ContainsIdentifiers => Names.Count != 0 || OtherNames.Count != 0;

    /// <summary>
    /// The type that the semantic read found for the expression. It is set on the arguments of a call and a resource.
    /// </summary>
    public PlanNodeTypedExpressionInfo? Typed { get; init; }

    /// <summary>
    /// The expression names a method that converts to a delegate, so it has no type of its own.
    /// </summary>
    public bool IsDelegateMethodGroup { get; init; }
}
