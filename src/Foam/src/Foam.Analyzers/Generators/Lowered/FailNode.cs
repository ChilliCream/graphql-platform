using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

internal sealed record FailNode(string Type, ScopedCompute Compute, LocationInfo? Location) : LoweredNode
{
    public override T Accept<T>(LoweredVisitor<T> visitor) => visitor.VisitFail(this);
}
