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
        var walk = new PathWalk(path, compositeSchema, selectionSetIndex, terminalSelectionSetId);
        var operationType = compositeSchema.GetOperationType(operationDefinitionNode.Operation);
        var segments = new Stack<ISelectionPathSegment>();

        if (walk.Descend(0, operationDefinitionNode.SelectionSet, operationType, segments))
        {
            return segments;
        }

        // A path that leads to exactly one place takes it without the selection set ID.
        return walk.Places == 1 ? walk.FirstPlace : null;
    }

    // The selection set is the terminal one or holds it in an anonymous fragment, which adds no
    // segment to a path.
    private static bool IsTerminalOrAnonymousBelow(
        SelectionSetNode selectionSet,
        ISelectionSetIndex index,
        uint terminalSelectionSetId)
    {
        if (IsTerminal(selectionSet, index, terminalSelectionSetId))
        {
            return true;
        }

        foreach (var selection in selectionSet.Selections)
        {
            if (selection is InlineFragmentNode { TypeCondition: null } anonymousFragment
                && IsTerminalOrAnonymousBelow(
                    anonymousFragment.SelectionSet,
                    index,
                    terminalSelectionSetId))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsTerminal(
        SelectionSetNode selectionSet,
        ISelectionSetIndex index,
        uint terminalSelectionSetId)
    {
        if (!index.IsRegistered(selectionSet))
        {
            return false;
        }

        var id = index.GetId(selectionSet);

        if (id == terminalSelectionSetId)
        {
            return true;
        }

        // account for cloned selection-set IDs in either direction
        if (index.TryGetOriginalIdFromCloned(terminalSelectionSetId, out var originalTerminal)
            && id == originalTerminal)
        {
            return true;
        }

        return index.TryGetOriginalIdFromCloned(id, out var originalId)
            && originalId == terminalSelectionSetId;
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

    // The walk of one selection path through an operation: field segments match fields by
    // response name, and the walk stops at the first place that ends at the terminal selection set.
    private sealed class PathWalk(
        SelectionPath path,
        FusionSchemaDefinition schema,
        ISelectionSetIndex index,
        uint terminalSelectionSetId)
    {
        /// <summary>
        /// Gets the number of places the walk reached at the end of the path.
        /// </summary>
        public int Places { get; private set; }

        /// <summary>
        /// Gets the segments of the first place the walk reached that does not end at the terminal
        /// selection set, or <c>null</c> if there is none.
        /// </summary>
        public Stack<ISelectionPathSegment>? FirstPlace { get; private set; }

        /// <summary>
        /// Walks the path from the segment at <paramref name="segmentIndex"/> into
        /// <paramref name="selectionSet"/>, and returns <c>true</c> with the segments of the place
        /// on <paramref name="segments"/> when it stops.
        /// </summary>
        public bool Descend(
            int segmentIndex,
            SelectionSetNode selectionSet,
            IOutputTypeDefinition type,
            Stack<ISelectionPathSegment> segments)
        {
            if (segmentIndex == path.Length)
            {
                Places++;

                if (IsTerminalOrAnonymousBelow(selectionSet, index, terminalSelectionSetId))
                {
                    return true;
                }

                FirstPlace ??= new Stack<ISelectionPathSegment>(segments.Reverse());
                return false;
            }

            var segment = path[segmentIndex];

            switch (segment.Kind)
            {
                case SelectionPathSegmentKind.Root or SelectionPathSegmentKind.Field:
                    return type is FusionComplexTypeDefinition complexType
                        && DescendIntoFields(segmentIndex, selectionSet, complexType, segments);

                case SelectionPathSegmentKind.InlineFragment:
                    return DescendIntoFragment(segmentIndex, selectionSet, type, segments);

                default:
                    throw new NotImplementedException(
                        $"Segment kind '{segment.Kind}' is not supported.");
            }
        }

        // Every field with the response name of the segment is tried, those of the selection set
        // first and then those in its anonymous fragments.
        private bool DescendIntoFields(
            int segmentIndex,
            SelectionSetNode selectionSet,
            FusionComplexTypeDefinition type,
            Stack<ISelectionPathSegment> segments)
        {
            var responseName = path[segmentIndex].Name;

            foreach (var selection in selectionSet.Selections)
            {
                if (selection is FieldNode { SelectionSet: { } childSelectionSet } fieldNode
                    && (fieldNode.Alias?.Value ?? fieldNode.Name.Value) == responseName
                    && type.Fields.TryGetField(
                        fieldNode.Name.Value,
                        allowInaccessibleFields: true,
                        out var field))
                {
                    segments.Push(new FieldSelectionSegment(fieldNode, field));

                    if (Descend(
                        segmentIndex + 1,
                        childSelectionSet,
                        field.Type.NamedType<IOutputTypeDefinition>(),
                        segments))
                    {
                        return true;
                    }

                    segments.Pop();
                }
            }

            foreach (var selection in selectionSet.Selections)
            {
                if (selection is InlineFragmentNode { TypeCondition: null } anonymousFragment)
                {
                    segments.Push(new InlineFragmentSegment(anonymousFragment, null));

                    if (DescendIntoFields(
                        segmentIndex,
                        anonymousFragment.SelectionSet,
                        type,
                        segments))
                    {
                        return true;
                    }

                    segments.Pop();
                }
            }

            return false;
        }

        // A type segment leads to one fragment: the first inline fragment with the type condition,
        // or, below an abstract type without one, the selection set of the abstract type itself.
        private bool DescendIntoFragment(
            int segmentIndex,
            SelectionSetNode selectionSet,
            IOutputTypeDefinition type,
            Stack<ISelectionPathSegment> segments)
        {
            var typeName = path[segmentIndex].Name;
            var segmentCount = segments.Count;

            var fragment = FindThroughAnonymousFragments<InlineFragmentNode>(
                selectionSet,
                f => f.TypeCondition?.Name.Value == typeName,
                segments);

            if (fragment is null
                && type.IsAbstractType()
                && schema.Types.TryGetType<FusionObjectTypeDefinition>(
                    typeName,
                    allowInaccessibleFields: true,
                    out var segmentType)
                && schema.GetPossibleTypes(type, includeInaccessible: true).Contains(segmentType))
            {
                fragment = new InlineFragmentNode(
                    null,
                    new NamedTypeNode(typeName),
                    [],
                    selectionSet);
            }

            if (fragment is not null
                && schema.Types.TryGetType<IOutputTypeDefinition>(
                    typeName,
                    allowInaccessibleFields: true,
                    out var typeCondition))
            {
                segments.Push(new InlineFragmentSegment(fragment, typeCondition));

                if (Descend(segmentIndex + 1, fragment.SelectionSet, typeCondition, segments))
                {
                    return true;
                }
            }

            while (segments.Count > segmentCount)
            {
                segments.Pop();
            }

            return false;
        }
    }

    internal interface ISelectionPathSegment;

    internal sealed record FieldSelectionSegment(FieldNode Node, FusionOutputFieldDefinition Field)
        : ISelectionPathSegment;

    internal sealed record InlineFragmentSegment(
        InlineFragmentNode Node,
        IOutputTypeDefinition? TypeCondition) : ISelectionPathSegment;
}
