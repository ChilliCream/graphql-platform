using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

// Type is the value type of the child.
internal sealed record InvokeNode(string Type, LoweredNode Child, LocationInfo? Location) : LoweredNode
{
    public override T Accept<T>(LoweredVisitor<T> visitor) => visitor.VisitInvoke(this);
}
