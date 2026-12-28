using System.Collections.Immutable;

namespace HotChocolate.Fusion.Execution.ApolloFederation;

internal readonly record struct RepresentationShapes(
    ImmutableArray<RepresentationShapeNode> Live,
    ImmutableArray<RepresentationShapeNode> Snapshot);
