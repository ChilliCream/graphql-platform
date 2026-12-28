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
    /// Reverses a selection path through the fragments that lead to the terminal selection set.
    /// When no way ends there, returns the result of <see cref="ReverseSelectionPath"/>, or the
    /// first way that resolves the path when that result is <c>null</c>.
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
    internal static Stack<ISelectionPathSegment>? ReverseSelectionPathToTerminal(
        OperationDefinitionNode operationDefinitionNode,
        SelectionPath path,
        FusionSchemaDefinition compositeSchema,
        ISelectionSetIndex selectionSetIndex,
        uint terminalSelectionSetId)
    {
        var segments = ReverseSelectionPath(
            operationDefinitionNode,
            path,
            compositeSchema,
            selectionSetIndex,
            terminalSelectionSetId);

        if (segments is not null && EndsAtTerminal(segments, selectionSetIndex, terminalSelectionSetId))
        {
            return segments;
        }

        // The first fragment of a type segment may not hold the rest of the path, or another
        // fragment may lead to the terminal selection set.
        var rootType = compositeSchema.GetOperationType(operationDefinitionNode.Operation);
        var found = new Stack<ISelectionPathSegment>();

        if (TryFindSelectionPath(
            path,
            0,
            rootType,
            operationDefinitionNode.SelectionSet,
            compositeSchema,
            selectionSetIndex,
            terminalSelectionSetId,
            requireTerminal: true,
            found))
        {
            return found;
        }

        if (segments is not null)
        {
            return segments;
        }

        found.Clear();

        return TryFindSelectionPath(
            path,
            0,
            rootType,
            operationDefinitionNode.SelectionSet,
            compositeSchema,
            selectionSetIndex,
            terminalSelectionSetId,
            requireTerminal: false,
            found)
            ? found
            : null;
    }

    // Walks every way through the fragments of each type segment, and for a type segment below an
    // abstract type also the selection set of the abstract type itself. With requireTerminal, only
    // a way that ends at the terminal selection set is taken.
    private static bool TryFindSelectionPath(
        SelectionPath path,
        int segmentIndex,
        IOutputTypeDefinition currentType,
        SelectionSetNode currentSelectionSetNode,
        FusionSchemaDefinition compositeSchema,
        ISelectionSetIndex selectionSetIndex,
        uint terminalSelectionSetId,
        bool requireTerminal,
        Stack<ISelectionPathSegment> segments)
    {
        if (segmentIndex == path.Length)
        {
            return !requireTerminal || EndsAtTerminal(segments, selectionSetIndex, terminalSelectionSetId);
        }

        var segment = path[segmentIndex];
        var depth = segments.Count;

        switch (segment.Kind)
        {
            case SelectionPathSegmentKind.Root or SelectionPathSegmentKind.Field:
                if (currentType is not FusionComplexTypeDefinition complexType)
                {
                    return false;
                }

                var fieldAliasOrName = segment.Name;

                foreach (var fieldSelection in FindAllThroughAnonymousFragments<FieldNode>(
                    currentSelectionSetNode,
                    f => f.Name.Value == fieldAliasOrName || f.Alias?.Value == fieldAliasOrName,
                    segments))
                {
                    // A match by alias can be a leaf, which the path cannot go through.
                    if (fieldSelection.SelectionSet is not { } childSelectionSet
                        || !complexType.Fields.TryGetField(
                            fieldSelection.Name.Value,
                            allowInaccessibleFields: true,
                            out var field))
                    {
                        continue;
                    }

                    var mark = segments.Count;
                    segments.Push(new FieldSelectionSegment(fieldSelection, field));

                    if (TryFindSelectionPath(
                        path,
                        segmentIndex + 1,
                        field.Type.NamedType<IOutputTypeDefinition>(),
                        childSelectionSet,
                        compositeSchema,
                        selectionSetIndex,
                        terminalSelectionSetId,
                        requireTerminal,
                        segments))
                    {
                        return true;
                    }

                    PopTo(segments, mark);
                }

                return false;

            case SelectionPathSegmentKind.InlineFragment:
                foreach (var inlineFragmentSelection in FindAllThroughAnonymousFragments<InlineFragmentNode>(
                    currentSelectionSetNode,
                    f => f.TypeCondition?.Name.Value == segment.Name,
                    segments))
                {
                    if (!compositeSchema.Types.TryGetType(
                        inlineFragmentSelection.TypeCondition!.Name.Value,
                        allowInaccessibleFields: true,
                        out IOutputTypeDefinition? typeCondition))
                    {
                        return false;
                    }

                    var mark = segments.Count;
                    segments.Push(new InlineFragmentSegment(inlineFragmentSelection, typeCondition));

                    if (TryFindSelectionPath(
                        path,
                        segmentIndex + 1,
                        typeCondition,
                        inlineFragmentSelection.SelectionSet,
                        compositeSchema,
                        selectionSetIndex,
                        terminalSelectionSetId,
                        requireTerminal,
                        segments))
                    {
                        return true;
                    }

                    PopTo(segments, mark);
                }

                // A concrete type segment below an abstract type narrows the selection set of the
                // abstract type itself.
                if (currentType.IsAbstractType()
                    && compositeSchema.Types.TryGetType<FusionObjectTypeDefinition>(
                        segment.Name,
                        allowInaccessibleFields: true,
                        out var segmentType)
                    && compositeSchema.GetPossibleTypes(currentType, includeInaccessible: true).Contains(segmentType))
                {
                    segments.Push(
                        new InlineFragmentSegment(
                            new InlineFragmentNode(null, new NamedTypeNode(segment.Name), [], currentSelectionSetNode),
                            segmentType));

                    if (TryFindSelectionPath(
                        path,
                        segmentIndex + 1,
                        segmentType,
                        currentSelectionSetNode,
                        compositeSchema,
                        selectionSetIndex,
                        terminalSelectionSetId,
                        requireTerminal,
                        segments))
                    {
                        return true;
                    }

                    PopTo(segments, depth);
                }

                return false;

            default:
                return false;
        }
    }

    // A way ends at the terminal selection set when the selection set of its last segment has the
    // terminal identifier. The way to the operation root ends there.
    private static bool EndsAtTerminal(
        Stack<ISelectionPathSegment> segments,
        ISelectionSetIndex index,
        uint terminalSelectionSetId)
    {
        if (!segments.TryPeek(out var last))
        {
            return true;
        }

        return last switch
        {
            FieldSelectionSegment f => ChildSelectionSetIdMatches(f.Node, index, terminalSelectionSetId),
            InlineFragmentSegment f => SelectionSetIdMatches(f.Node.SelectionSet, index, terminalSelectionSetId),
            _ => false
        };
    }

    private static void PopTo(Stack<ISelectionPathSegment> segments, int depth)
    {
        while (segments.Count > depth)
        {
            segments.Pop();
        }
    }

    // Yields the matching selections in the order FindThroughAnonymousFragments searches them. While
    // a selection is yielded, the anonymous fragments that lead to it are on the stack.
    private static IEnumerable<T> FindAllThroughAnonymousFragments<T>(
        SelectionSetNode selectionSetNode,
        Func<T, bool> predicate,
        Stack<ISelectionPathSegment> segments) where T : class, ISelectionNode
    {
        var depth = segments.Count;

        foreach (var selection in selectionSetNode.Selections)
        {
            if (selection is T candidate && predicate(candidate))
            {
                yield return candidate;
            }
        }

        foreach (var selection in selectionSetNode.Selections)
        {
            if (selection is InlineFragmentNode { TypeCondition: null } anonymousFragment)
            {
                segments.Push(new InlineFragmentSegment(anonymousFragment, null));

                foreach (var candidate in FindAllThroughAnonymousFragments(
                    anonymousFragment.SelectionSet,
                    predicate,
                    segments))
                {
                    yield return candidate;
                }

                PopTo(segments, depth);
            }
        }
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
        => field.SelectionSet is { } childSelectionSet
            && SelectionSetIdMatches(childSelectionSet, index, terminalSelectionSetId);

    private static bool SelectionSetIdMatches(
        SelectionSetNode selectionSet,
        ISelectionSetIndex index,
        uint terminalSelectionSetId)
    {
        if (!index.IsRegistered(selectionSet))
        {
            return false;
        }

        var childId = index.GetId(selectionSet);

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
