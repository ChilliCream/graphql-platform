using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

internal sealed record ForEachNode(
    LoweredNode Source,
    Slot Item,
    LoweredNode Body,
    string BodyType,
    LocationInfo? BodyLocation,
    LocationInfo? Location) : LoweredNode
{
    public override T Accept<T>(LoweredVisitor<T> visitor) => visitor.VisitForEach(this);
}
