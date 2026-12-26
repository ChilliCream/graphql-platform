namespace Foam.Analyzers.Models;

/// <summary>
/// The operands of one <c>Then</c>, <c>Do</c> or <c>Map</c> call as authored.
/// </summary>
internal sealed record ContinuationOperandsInfo(OperandInfo Source)
{
    // The source has a span and flags only. Its names are recorded by the operations inside it.

    // The lambda body or projection. A method group and a step value have none.
    public OperandInfo? Body { get; init; }

    public string? ReturnType { get; init; }

    // The result type Do names with its type arguments or with a cast to IStep<T>.
    public string? ActionType { get; init; }
}
