using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

internal sealed record CallNode(PlanOperationInfo Call, CallTarget Target, string Type, ScopedCompute Factory)
    : LoweredNode
{
    /// <summary>
    /// The number of the call among the calls of its step in the composition, or 0 when the step is unknown.
    /// </summary>
    public int Number { get; init; }

    // A call of an unavailable step has no compiled form.
    public bool HasCompiledForm => Call.Call is not { IsInvalid: true };

    // A step that the plan only knows as IStep<T> can return any failure.
    public bool CanFail
        => Call.HasOpenErrors
        || Call.Call is not { CanFail: false }
        || Target is { FactoryMethod: "CallAsync", IsSynchronous: false, ExpectedFactory: null };

    public override T Accept<T>(LoweredVisitor<T> visitor) => visitor.VisitCall(this);
}
