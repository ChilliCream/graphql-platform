using System.Collections.Immutable;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning.Partitioners;

internal sealed record SelectionSetPartitionerResult(
    SelectionSetNode? Resolvable,
    ImmutableStack<ConditionedSelectionSet> Unresolvable,
    ImmutableStack<ConditionedFieldSelection> FieldsWithRequirements,
    ISelectionSetIndex SelectionSetIndex);
