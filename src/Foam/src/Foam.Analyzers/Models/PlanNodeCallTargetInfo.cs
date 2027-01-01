using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

internal readonly record struct PlanNodeCallTargetInfo(string Address, string? StepType)
{
    public StepIdentityInfo? LocalLink { get; init; }

    public TextSpan? PrivateCallName { get; init; }

    public string? SharedPlan { get; init; }

    public string? Rejection { get; init; }

    public TextSpan? RejectionSpan { get; init; }

    // The step's type parameter when the call's type argument follows the result type that
    // lowering infers. Lowering has no type argument when that result is the parameter itself.
    public string? OpenResult { get; init; }

    public string? RejectedType { get; init; }

    public string? TypeArgumentsExample { get; init; }

    public string? FactoryResult { get; init; }

    public string? ContractStepType { get; init; }

    public bool HasLocalServices { get; init; }

    // The leaf of another assembly whose public plan declares its services.
    public string? LeafPlan { get; init; }

    // These are substituted with the types inferred by lowering when the authored call
    // itself is unresolved (e.g. a factory lambda without a C# target before generation).
    public const string ChildType = "#child";
    public const string ResultType = "#result";
}
