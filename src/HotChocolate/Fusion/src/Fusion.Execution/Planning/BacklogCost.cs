using System.Collections.Immutable;

namespace HotChocolate.Fusion.Planning;

/// <summary>
/// Tracks the steering estimates and the minimum operation count for the backlog.
/// </summary>
/// <param name="MinimumCost">
/// Sum of the steering weights for all backlog items.
/// </param>
/// <param name="MinimumOperationCount">
/// Lower bound on the number of operations still to be materialized.
/// </param>
/// <param name="MaxProjectedDepth">
/// The deepest level at which backlog items are expected to produce operations.
/// </param>
/// <param name="ProjectedOpsPerLevel">
/// How many operations each depth level is expected to add.
/// </param>
internal readonly record struct BacklogCost(
    double MinimumCost,
    int MinimumOperationCount,
    int MaxProjectedDepth,
    ImmutableDictionary<int, int> ProjectedOpsPerLevel)
{
    /// <summary>
    /// Gets an empty backlog cost state with no projected operations.
    /// </summary>
    public static BacklogCost Empty { get; } =
#if NET10_0_OR_GREATER
        new(0.0, 0, 0, []);
#else
        new(0.0, 0, 0, ImmutableDictionary<int, int>.Empty);
#endif
}
