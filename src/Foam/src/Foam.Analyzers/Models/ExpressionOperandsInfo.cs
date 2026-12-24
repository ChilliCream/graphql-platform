using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

/// <summary>
/// What lowering reads from the expression of a call, a step value, <c>Ok</c>, <c>Error</c> or a mapped error.
/// <c>Ok</c> copies only its argument, so its expression has a span and flags. So has a mapped error.
/// </summary>
internal sealed record ExpressionOperandsInfo(OperandInfo Expression)
{
    // The arguments of an invocation or of new. An extension receiver is not one of them.
    public EquatableArray<OperandInfo> Arguments { get; init; }

    public bool IsInvocation { get; init; }

    // The type arguments written on the called or constructed name.
    public int TypeArgumentCount { get; init; }

    public string? FirstTypeArgument { get; init; }

    public bool IsExplicitNullableOk { get; init; }

    // Where a rewrite of the whole expression can restart its line mapping.
    public int FirstTokenEnd { get; init; }
}
