using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

// PlanNode.Ok of the unit value. IsLocated tells whether the factory takes the location, which may be null.
internal sealed record UnitNode(bool IsLocated, LocationInfo? Location) : LoweredNode
{
    public override T Accept<T>(LoweredVisitor<T> visitor) => visitor.VisitUnit(this);
}
