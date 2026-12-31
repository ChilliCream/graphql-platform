using HotChocolate.Fusion.Execution.Nodes;

namespace HotChocolate.Fusion.Execution.Results;

internal sealed partial class EntityReuseCandidateMap
{
    /// <summary>
    /// Records the result fields that an execution node kind added by a host of the planner
    /// writes. A node whose writes are not recorded makes the plan execute without entity reuse.
    /// </summary>
    /// <param name="node">
    /// An execution node that is none of the built-in node kinds.
    /// </param>
    /// <param name="writers">
    /// The nodes that write each result field, keyed by result path and response name.
    /// </param>
    /// <param name="recorded">
    /// Set to <c>true</c> when the writes of the node are recorded.
    /// </param>
    static partial void RecordAdditionalNodeWriters(
        ExecutionNode node,
        Dictionary<(string Path, string ResponseName), HashSet<int>> writers,
        ref bool recorded);
}
