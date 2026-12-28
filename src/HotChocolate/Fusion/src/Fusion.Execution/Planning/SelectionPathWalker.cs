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
        IOutputTypeDefinition rootType =
            compositeSchema.GetOperationType(operationDefinitionNode.Operation);
        var rootSelectionSet = operationDefinitionNode.SelectionSet;
        var segments = new Stack<ISelectionPathSegment>();

        if (TryCollectSegments(
            rootSelectionSet,
            rootType,
            path,
            pathIndex: 0,
            compositeSchema,
            selectionSetIndex,
            terminalSelectionSetId,
            requireTerminalSelectionSetIdMatch: true,
            segments))
        {
            return segments;
        }

        segments.Clear();

        if (TryCollectSegments(
            rootSelectionSet,
            rootType,
            path,
            pathIndex: 0,
            compositeSchema,
            selectionSetIndex,
            terminalSelectionSetId,
            requireTerminalSelectionSetIdMatch: false,
            segments))
        {
            return segments;
        }

        return null;
    }

    private static bool TryCollectSegments(
        SelectionSetNode currentSelectionSetNode,
        IOutputTypeDefinition currentType,
        SelectionPath path,
        int pathIndex,
        FusionSchemaDefinition compositeSchema,
        ISelectionSetIndex selectionSetIndex,
        uint terminalSelectionSetId,
        bool requireTerminalSelectionSetIdMatch,
        Stack<ISelectionPathSegment> segments)
    {
        if (pathIndex == path.Length)
        {
            return true;
        }

        var segment = path[pathIndex];

        switch (segment.Kind)
        {
            case SelectionPathSegmentKind.Root or SelectionPathSegmentKind.Field:
                return TryMatchFieldSegment(
                    currentSelectionSetNode,
                    currentType,
                    path,
                    pathIndex,
                    segment.Name,
                    compositeSchema,
                    selectionSetIndex,
                    terminalSelectionSetId,
                    requireTerminalSelectionSetIdMatch,
                    segments);

            case SelectionPathSegmentKind.InlineFragment:
                return TryMatchInlineFragmentSegment(
                    currentSelectionSetNode,
                    currentType,
                    path,
                    pathIndex,
                    segment.Name,
                    compositeSchema,
                    selectionSetIndex,
                    terminalSelectionSetId,
                    requireTerminalSelectionSetIdMatch,
                    segments);

            default:
                throw new NotImplementedException(
                    $"Segment kind '{segment.Kind}' is not supported.");
        }
    }

    private static bool TryMatchFieldSegment(
        SelectionSetNode currentSelectionSetNode,
        IOutputTypeDefinition currentType,
        SelectionPath path,
        int pathIndex,
        string fieldAliasOrName,
        FusionSchemaDefinition compositeSchema,
        ISelectionSetIndex selectionSetIndex,
        uint terminalSelectionSetId,
        bool requireTerminalSelectionSetIdMatch,
        Stack<ISelectionPathSegment> segments)
    {
        if (currentType is not FusionComplexTypeDefinition complexType)
        {
            return false;
        }

        var isTerminal = pathIndex == path.Length - 1;

        foreach (var selection in currentSelectionSetNode.Selections)
        {
            if (selection is not FieldNode candidate)
            {
                continue;
            }

            if (candidate.Name.Value != fieldAliasOrName
                && candidate.Alias?.Value != fieldAliasOrName)
            {
                continue;
            }

            if (requireTerminalSelectionSetIdMatch
                && isTerminal
                && !ChildSelectionSetIdMatches(candidate, selectionSetIndex, terminalSelectionSetId))
            {
                continue;
            }

            if (!isTerminal && candidate.SelectionSet is null)
            {
                continue;
            }

            if (!complexType.Fields.TryGetField(
                candidate.Name.Value,
                allowInaccessibleFields: true,
                out var field))
            {
                continue;
            }

            var savedCount = segments.Count;
            segments.Push(new FieldSelectionSegment(candidate, field));

            if (isTerminal
                || TryCollectSegments(
                    candidate.SelectionSet!,
                    field.Type.NamedType<IOutputTypeDefinition>(),
                    path,
                    pathIndex + 1,
                    compositeSchema,
                    selectionSetIndex,
                    terminalSelectionSetId,
                    requireTerminalSelectionSetIdMatch,
                    segments))
            {
                return true;
            }

            PopTo(segments, savedCount);
        }

        foreach (var selection in currentSelectionSetNode.Selections)
        {
            if (selection is InlineFragmentNode { TypeCondition: null } anonymousFragment)
            {
                var savedCount = segments.Count;
                segments.Push(new InlineFragmentSegment(anonymousFragment, null));

                if (TryMatchFieldSegment(
                    anonymousFragment.SelectionSet,
                    currentType,
                    path,
                    pathIndex,
                    fieldAliasOrName,
                    compositeSchema,
                    selectionSetIndex,
                    terminalSelectionSetId,
                    requireTerminalSelectionSetIdMatch,
                    segments))
                {
                    return true;
                }

                PopTo(segments, savedCount);
            }
        }

        return false;
    }

    private static bool TryMatchInlineFragmentSegment(
        SelectionSetNode currentSelectionSetNode,
        IOutputTypeDefinition currentType,
        SelectionPath path,
        int pathIndex,
        string typeName,
        FusionSchemaDefinition compositeSchema,
        ISelectionSetIndex selectionSetIndex,
        uint terminalSelectionSetId,
        bool requireTerminalSelectionSetIdMatch,
        Stack<ISelectionPathSegment> segments)
    {
        uint? concreteBranchId =
            selectionSetIndex.IsRegistered(currentSelectionSetNode)
            && selectionSetIndex.TryGetConcreteBranchId(
                selectionSetIndex.GetId(currentSelectionSetNode),
                typeName,
                out var branchId)
                ? branchId
                : null;

        if (!compositeSchema.Types.TryGetType(
            typeName,
            allowInaccessibleFields: true,
            out IOutputTypeDefinition? typeCondition))
        {
            return false;
        }

        if (TryMatchExplicitInlineFragment(
            currentSelectionSetNode,
            typeCondition,
            concreteBranchId,
            path,
            pathIndex,
            typeName,
            compositeSchema,
            selectionSetIndex,
            terminalSelectionSetId,
            requireTerminalSelectionSetIdMatch,
            segments))
        {
            return true;
        }

        // A concrete type segment below an abstract type without a matching fragment
        // narrows the selection set of the abstract type itself.
        if (currentType.IsAbstractType()
            && typeCondition is FusionObjectTypeDefinition segmentType
            && compositeSchema
                .GetPossibleTypes(currentType, includeInaccessible: true)
                .Contains(segmentType))
        {
            var synthesized = new InlineFragmentNode(
                null,
                new NamedTypeNode(typeName),
                [],
                currentSelectionSetNode);
            var savedCount = segments.Count;
            segments.Push(new InlineFragmentSegment(synthesized, typeCondition, concreteBranchId));

            if (TryCollectSegments(
                currentSelectionSetNode,
                typeCondition,
                path,
                pathIndex + 1,
                compositeSchema,
                selectionSetIndex,
                terminalSelectionSetId,
                requireTerminalSelectionSetIdMatch,
                segments))
            {
                return true;
            }

            PopTo(segments, savedCount);
        }

        return false;
    }

    private static bool TryMatchExplicitInlineFragment(
        SelectionSetNode currentSelectionSetNode,
        IOutputTypeDefinition typeCondition,
        uint? concreteBranchId,
        SelectionPath path,
        int pathIndex,
        string typeName,
        FusionSchemaDefinition compositeSchema,
        ISelectionSetIndex selectionSetIndex,
        uint terminalSelectionSetId,
        bool requireTerminalSelectionSetIdMatch,
        Stack<ISelectionPathSegment> segments)
    {
        foreach (var selection in currentSelectionSetNode.Selections)
        {
            if (selection is InlineFragmentNode candidate
                && candidate.TypeCondition?.Name.Value == typeName)
            {
                var savedCount = segments.Count;
                segments.Push(
                    new InlineFragmentSegment(candidate, typeCondition, concreteBranchId));

                if (TryCollectSegments(
                    candidate.SelectionSet,
                    typeCondition,
                    path,
                    pathIndex + 1,
                    compositeSchema,
                    selectionSetIndex,
                    terminalSelectionSetId,
                    requireTerminalSelectionSetIdMatch,
                    segments))
                {
                    return true;
                }

                PopTo(segments, savedCount);
            }
        }

        foreach (var selection in currentSelectionSetNode.Selections)
        {
            if (selection is InlineFragmentNode { TypeCondition: null } anonymousFragment)
            {
                var savedCount = segments.Count;
                segments.Push(new InlineFragmentSegment(anonymousFragment, null));

                if (TryMatchExplicitInlineFragment(
                    anonymousFragment.SelectionSet,
                    typeCondition,
                    concreteBranchId,
                    path,
                    pathIndex,
                    typeName,
                    compositeSchema,
                    selectionSetIndex,
                    terminalSelectionSetId,
                    requireTerminalSelectionSetIdMatch,
                    segments))
                {
                    return true;
                }

                PopTo(segments, savedCount);
            }
        }

        return false;
    }

    private static void PopTo(Stack<ISelectionPathSegment> segments, int savedCount)
    {
        while (segments.Count > savedCount)
        {
            segments.Pop();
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

    internal interface ISelectionPathSegment;

    internal sealed record FieldSelectionSegment(FieldNode Node, FusionOutputFieldDefinition Field)
        : ISelectionPathSegment;

    internal sealed record InlineFragmentSegment(
        InlineFragmentNode Node,
        IOutputTypeDefinition? TypeCondition,
        uint? SelectionSetId = null) : ISelectionPathSegment;
}
