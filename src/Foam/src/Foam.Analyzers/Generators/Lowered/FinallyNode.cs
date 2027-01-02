using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

// Type is the value type of the body.
internal sealed record FinallyNode(string Type, LoweredNode Body, LoweredNode Cleanup, LocationInfo? Location)
    : LoweredNode
{
    public override T Accept<T>(LoweredVisitor<T> visitor) => visitor.VisitFinally(this);
}
