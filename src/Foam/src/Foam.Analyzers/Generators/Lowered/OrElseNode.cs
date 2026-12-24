using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

internal sealed record OrElseNode(
    string Type,
    LoweredNode Source,
    Slot Slot,
    LoweredNode Handler,
    LocationInfo? HandlerLocation,
    LocationInfo? Location) : LoweredNode
{
    public override T Accept<T>(LoweredVisitor<T> visitor) => visitor.VisitOrElse(this);
}
