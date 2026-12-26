using System.Collections.Immutable;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

// The test selects an arm by its index. Unreachable is the compute of the default arm.
internal sealed record SwitchNode(
    string Type,
    LoweredNode Test,
    ImmutableArray<LoweredNode> Arms,
    string Unreachable,
    LocationInfo? Location) : LoweredNode
{
    public override T Accept<T>(LoweredVisitor<T> visitor) => visitor.VisitSwitch(this);
}
