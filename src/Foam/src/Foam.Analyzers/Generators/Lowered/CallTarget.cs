namespace Foam.Analyzers.Generators;

// The factory that a call of a lowered plan uses and the step it creates.
internal sealed record CallTarget(
    string FactoryMethod,
    string StepType,
    string Plan = "",
    string? ExpectedFactory = null)
{
    /// <summary>
    /// Whether the author wrote the step as a synchronous leaf.
    /// </summary>
    public bool IsSynchronous { get; init; }

    public string? ServiceOwner { get; init; }

    public string? LeafPlan { get; init; }

    public string? ContractStepType { get; init; }

    public (int Index, string Parameter, LoweredNode Construction)? ChildArgument { get; init; }

    public string ReturnType => ExpectedFactory ?? StepType;
}
