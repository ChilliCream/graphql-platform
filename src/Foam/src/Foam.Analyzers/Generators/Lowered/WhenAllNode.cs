using System.Collections.Immutable;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

// Type is the tuple of the branch types.
internal sealed record WhenAllNode(
    string Type,
    ImmutableArray<(string Type, LoweredNode Body)> Branches,
    LocationInfo? Location) : LoweredNode
{
    public override T Accept<T>(LoweredVisitor<T> visitor) => visitor.VisitWhenAll(this);
}
