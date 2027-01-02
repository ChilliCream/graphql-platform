using System.Collections.Immutable;

namespace Foam;

internal readonly record struct PlanExplainBinding(
    ImmutableArray<string> Names,
    ImmutableArray<PlanExplainDeferred> Children);
