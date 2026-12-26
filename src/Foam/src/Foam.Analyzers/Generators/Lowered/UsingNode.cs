using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

// Type is the value type of the body. Without a release step the resource is disposed.
internal sealed record UsingNode(
    string Type,
    LoweredNode Acquire,
    Slot Resource,
    LoweredNode Body,
    LocationInfo? BodyLocation,
    LocationInfo? Location) : LoweredNode
{
    public (Slot Slot, LoweredNode Body, LocationInfo? Location)? Release { get; init; }

    public override T Accept<T>(LoweredVisitor<T> visitor) => visitor.VisitUsing(this);
}
