using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

internal sealed record ConditionalNode(
    string Type,
    LoweredNode Test,
    LoweredNode WhenTrue,
    LoweredNode WhenFalse,
    LocationInfo? Location) : LoweredNode
{
    public override T Accept<T>(LoweredVisitor<T> visitor) => visitor.VisitConditional(this);
}
