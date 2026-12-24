namespace Foam.Analyzers.Generators;

// The source node in a local of the plan type of its slot, which converts without a cast.
internal sealed record ConvertedNode(string Type, LoweredNode Source) : LoweredNode
{
    public override T Accept<T>(LoweredVisitor<T> visitor) => visitor.VisitConverted(this);
}
