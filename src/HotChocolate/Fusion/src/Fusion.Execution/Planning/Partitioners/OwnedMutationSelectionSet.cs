using HotChocolate.Execution;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning.Partitioners;

/// <summary>
/// A mutation root selection set that one branch of a replicated mutation group produces and
/// that the planner resolves against the connector source schema in <see cref="Owner"/> only.
/// </summary>
internal sealed record OwnedMutationSelectionSet(
    uint Id,
    SelectionSetNode Node,
    FusionObjectTypeDefinition MutationType,
    string Owner)
    : SelectionSet(Id, Node, MutationType, SelectionPath.Root);
