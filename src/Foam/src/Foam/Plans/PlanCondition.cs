using System.Collections.Immutable;

namespace Foam;

/// <summary>
/// The known conditions on a step input.
/// </summary>
public readonly record struct PlanCondition(
    string Input,
    ImmutableArray<string> Requires,
    ImmutableArray<string> Ensures);
