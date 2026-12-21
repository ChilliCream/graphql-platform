using HotChocolate.Execution;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Planning;

internal static class SelectionPathWalker
{
    /// <summary>
    /// Reverses a selection path into the concrete field and inline fragment selections that
    /// connect the operation root to the terminal selection set.
    /// </summary>
    /// <param name="operationDefinitionNode">The operation definition that owns the path.</param>
    /// <param name="path">The selection path to reverse.</param>
    /// <param name="compositeSchema">The composite schema used to resolve field and type metadata.</param>
    /// <param name="selectionSetIndex">The selection set index for the operation definition.</param>
    /// <param name="terminalSelectionSetId">The logical identifier of the terminal selection set.</param>
    /// <returns>
    /// A stack of path segments from the terminal selection set back to the operation root, or
    /// <c>null</c> when the path cannot be resolved.
    /// </returns>
    internal static Stack<ISelectionPathSegment>? ReverseSelectionPath(
        OperationDefinitionNode operationDefinitionNode,
        SelectionPath path,
        FusionSchemaDefinition compositeSchema,
        ISelectionSetIndex selectionSetIndex,
        uint terminalSelectionSetId)
    {
        IOutputTypeDefinition currentType = compositeSchema.GetOperationType(operationDefinitionNode.Operation);
        var currentSelectionSetNode = operationDefinitionNode.SelectionSet;

        var segments = new Stack<ISelectionPathSegment>();

        for (var i = 0; i < path.Length; i++)
        {
            var segment = path[i];

            switch (segment.Kind)
            {
                case SelectionPathSegmentKind.Root or SelectionPathSegmentKind.Field:
                    var fieldAliasOrName = segment.Name;

                    var fieldSelection = FindThroughAnonymousFragments<FieldNode>(
                        currentSelectionSetNode,
                        f => (f.Name.Value == fieldAliasOrName || f.Alias?.Value == fieldAliasOrName)
                            && ChildSelectionSetIdMatches(
                                f,
                                selectionSetIndex,
                                terminalSelectionSetId),
                        segments);

                    fieldSelection ??= FindThroughAnonymousFragments<FieldNode>(
                        currentSelectionSetNode,
                        f => f.Name.Value == fieldAliasOrName || f.Alias?.Value == fieldAliasOrName,
                        segments);

                    if (fieldSelection is null)
                    {
                        return null;
                    }

                    if (currentType is not FusionComplexTypeDefinition complexType
                        || !complexType.Fields.TryGetField(fieldSelection.Name.Value, allowInaccessibleFields: true, out var field))
                    {
                        return null;
                    }

                    currentType = field.Type.NamedType<IOutputTypeDefinition>();
                    currentSelectionSetNode = fieldSelection.SelectionSet!;

                    segments.Push(new FieldSelectionSegment(fieldSelection, field));

                    break;

                case SelectionPathSegmentKind.InlineFragment:
                    var inlineFragmentSelection = FindThroughAnonymousFragments<InlineFragmentNode>(
                        currentSelectionSetNode,
                        f => f.TypeCondition?.Name.Value == segment.Name,
                        segments);

                    // A concrete type segment below an abstract type without a matching fragment
                    // narrows the selection set of the abstract type itself.
                    if (inlineFragmentSelection is null
                        && currentType.IsAbstractType()
                        && compositeSchema.Types.TryGetType<FusionObjectTypeDefinition>(
                            segment.Name,
                            allowInaccessibleFields: true,
                            out var segmentType)
                        && compositeSchema.GetPossibleTypes(currentType, includeInaccessible: true).Contains(segmentType))
                    {
                        inlineFragmentSelection = new InlineFragmentNode(
                            null,
                            new NamedTypeNode(segment.Name),
                            [],
                            currentSelectionSetNode);
                    }

                    if (inlineFragmentSelection is null)
                    {
                        return null;
                    }

                    IOutputTypeDefinition? typeCondition = null;
                    if (inlineFragmentSelection.TypeCondition?.Name.Value is { } typeConditionName)
                    {
                        if (!compositeSchema.Types.TryGetType(
                            typeConditionName,
                            allowInaccessibleFields: true,
                            out typeCondition))
                        {
                            return null;
                        }

                        currentType = typeCondition;
                    }

                    currentSelectionSetNode = inlineFragmentSelection.SelectionSet;

                    segments.Push(new InlineFragmentSegment(inlineFragmentSelection, typeCondition));

                    break;

                default:
                    throw new NotImplementedException(
                        $"Segment kind '{segment.Kind}' is not supported.");
            }
        }

        return segments;
    }

    /// <summary>
    /// Determines whether a field's child selection set has the expected logical identifier.
    /// </summary>
    /// <param name="field">The field whose child selection set should be matched.</param>
    /// <param name="index">The selection set index that assigns logical identifiers.</param>
    /// <param name="terminalSelectionSetId">The logical identifier to match against.</param>
    /// <returns>
    /// <c>true</c> when the field's child selection set matches
    /// <paramref name="terminalSelectionSetId"/>, otherwise <c>false</c>.
    /// </returns>
    private static bool ChildSelectionSetIdMatches(
        FieldNode field,
        ISelectionSetIndex index,
        uint terminalSelectionSetId)
    {
        if (field.SelectionSet is not { } childSelectionSet
            || !index.IsRegistered(childSelectionSet))
        {
            return false;
        }

        var childId = index.GetId(childSelectionSet);

        if (childId == terminalSelectionSetId)
        {
            return true;
        }

        // account for cloned selection-set IDs in either direction
        if (index.TryGetOriginalIdFromCloned(terminalSelectionSetId, out var originalTerminal)
            && childId == originalTerminal)
        {
            return true;
        }

        if (index.TryGetOriginalIdFromCloned(childId, out var originalChild)
            && originalChild == terminalSelectionSetId)
        {
            return true;
        }

        return false;
    }

    private static T? FindThroughAnonymousFragments<T>(
        SelectionSetNode selectionSetNode,
        Func<T, bool> predicate,
        Stack<ISelectionPathSegment> segments) where T : class, ISelectionNode
    {
        foreach (var selection in selectionSetNode.Selections)
        {
            if (selection is T candidate && predicate(candidate))
            {
                return candidate;
            }
        }

        foreach (var selection in selectionSetNode.Selections)
        {
            if (selection is InlineFragmentNode { TypeCondition: null } anonymousFragment)
            {
                segments.Push(new InlineFragmentSegment(anonymousFragment, null));

                var found = FindThroughAnonymousFragments(
                    anonymousFragment.SelectionSet, predicate, segments);

                if (found is not null)
                {
                    return found;
                }

                segments.Pop();
            }
        }

        return null;
    }

    internal interface ISelectionPathSegment;

    internal sealed record FieldSelectionSegment(FieldNode Node, FusionOutputFieldDefinition Field)
        : ISelectionPathSegment;

    internal sealed record InlineFragmentSegment(
        InlineFragmentNode Node,
        IOutputTypeDefinition? TypeCondition) : ISelectionPathSegment;
}
