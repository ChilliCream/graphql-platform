using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

// BodyType is the value type of the body.
internal sealed record ParallelForEachNode(
    LoweredNode Source,
    Slot Item,
    LoweredNode Body,
    string BodyType,
    LoweredNode? Limit,
    bool CollectResults,
    LocationInfo? BodyLocation,
    LocationInfo? Location) : LoweredNode
{
    public override T Accept<T>(LoweredVisitor<T> visitor) => visitor.VisitParallelForEach(this);
}
