namespace Foam.Analyzers.Generators;

// The source node with the plan type of its slot.
internal sealed record CastNode(string Type, LoweredNode Source) : LoweredNode
{
    public override T Accept<T>(LoweredVisitor<T> visitor) => visitor.VisitCast(this);
}
