namespace Foam.Analyzers.Models;

/// <summary>
/// One call argument. A potential computation is only visited for a step-typed input.
/// </summary>
internal sealed record CallArgumentInfo(
    LocationInfo Location,
    string? Parameter,
    ValueReference? Variable,
    PlanOperationInfo? Computation,
    ValueExpressionInfo? Value = null)
{
    public string? Source { get; init; }

    // The argument's type in the compilation with generated factory declarations.
    public string? BoundType { get; init; }

    // The extension receiver has none. It is an operation of its own.
    public OperandInfo? Operand { get; init; }
}
