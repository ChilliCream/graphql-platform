using HotChocolate.Execution;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning.Partitioners;

internal sealed record OwnedMutationSelectionSet(
    uint Id,
    SelectionSetNode Node,
    FusionObjectTypeDefinition MutationType,
    string Owner)
    : SelectionSet(Id, Node, MutationType, SelectionPath.Root);
