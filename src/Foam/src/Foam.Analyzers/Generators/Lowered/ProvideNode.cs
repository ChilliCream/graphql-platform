using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

// Type is the value type of the body.
internal sealed record ProvideNode(
    string Type,
    string ResourceType,
    LoweredNode Resource,
    LoweredNode Body,
    LocationInfo? Location) : LoweredNode
{
    // Translates a cancellation of the body to a failure.
    public ScopedCompute? Cancellation { get; init; }

    public LocationInfo? CancellationLocation { get; init; }

    // A resource that may be null has no compiled form: the tree reports it, and the plan runs on the runtime entry.
    public bool HasCompiledForm { get; init; } = true;

    public override T Accept<T>(LoweredVisitor<T> visitor) => visitor.VisitProvide(this);
}
