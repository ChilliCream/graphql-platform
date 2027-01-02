using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

// PlanNode.Ok of a computed value. IsLocated tells whether the factory takes the location, which may be null.
internal sealed record ValueNode(string Type, ScopedCompute Compute, bool IsLocated, LocationInfo? Location)
    : LoweredNode
{
    public override T Accept<T>(LoweredVisitor<T> visitor) => visitor.VisitValue(this);
}
