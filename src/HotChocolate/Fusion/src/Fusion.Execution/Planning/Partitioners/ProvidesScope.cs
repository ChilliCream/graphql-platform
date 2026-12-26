using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning.Partitioners;

/// <summary>
/// The fields that the <c>@provides</c> directives above a selection set provide to it, and the
/// conditions that a selection gets when it needs one of these fields.
/// </summary>
internal sealed record ProvidesScope(
    SelectionSetNode Fields,
    ExecutionNodeCondition[] Conditions);
