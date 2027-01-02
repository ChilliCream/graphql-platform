using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

// PlanNode.Then, Do or Map, as Kind says.
internal sealed record SequenceNode(
    string Kind,
    LoweredNode First,
    Slot Slot,
    LoweredNode Second,
    LocationInfo? Location,
    LocationInfo? LambdaLocation) : LoweredNode
{
    // The first node only admits the second: it runs nothing, so the compiled form leaves it out.
    public bool IsAdmission { get; init; }

    public override T Accept<T>(LoweredVisitor<T> visitor) => visitor.VisitSequence(this);
}
