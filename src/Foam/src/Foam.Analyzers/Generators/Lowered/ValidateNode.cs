using System.Collections.Immutable;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

// Type is the tuple the branches fill.
internal sealed record ValidateNode(
    string Type,
    ImmutableArray<(string Type, LoweredNode Body)> Branches,
    LocationInfo? Location) : LoweredNode
{
    public override T Accept<T>(LoweredVisitor<T> visitor) => visitor.VisitValidate(this);
}
