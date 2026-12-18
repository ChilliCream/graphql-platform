using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Planning.Partitioners;

/// <summary>
/// Partitions a selection set by grouping selections according to their target types.
/// Creates a shared selection set containing fields that apply to the base type, and separate
/// selection sets for each concrete type that include both shared selections and type-specific selections.
/// This enables efficient query planning by allowing the planner to generate optimized requests
/// for each concrete type while preserving fragment directives and type conditions.
/// </summary>
internal sealed class SelectionSetByTypePartitioner(FusionSchemaDefinition schema)
{
    public SelectionSetByTypePartitionerResult Partition(SelectionSetByTypePartitionerInput input)
    {
        var indexBuilder = input.SelectionSetIndex.ToBuilder();
        var context = new Context { SharedType = input.SelectionSet.Type, SelectionSetIndexBuilder = indexBuilder };

        CollectSelections(input.SelectionSet.Node, input.SelectionSet.Type, context);

        var sharedSelectionSet =
            context.SharedSelections?.Count > 0
                ? new SelectionSetNode(context.SharedSelections)
                : null;

        if (sharedSelectionSet is not null)
        {
            indexBuilder.Register(input.SelectionSet.Id, sharedSelectionSet);
        }

        var selectionSetByType = ImmutableArray.CreateBuilder<SelectionSetByType>(context.SelectionsByType.Count);
        foreach (var (type, selections) in context.SelectionsByType.OrderBy(x => x.Key))
        {
            var selectionSetNode = new SelectionSetNode(
            [
                ..context.SharedSelections ?? [],
                ..selections
            ]);

            // Concrete branches are independently planned aggregates and must not
            // share the abstract input selection set's logical identity.
            indexBuilder.RegisterConcreteBranch(
                input.SelectionSet.Id,
                type,
                selectionSetNode);

            selectionSetByType.Add(new SelectionSetByType(
                (FusionObjectTypeDefinition)schema.Types.GetType(type, allowInaccessibleFields: true),
                selectionSetNode));
        }

        return new SelectionSetByTypePartitionerResult(sharedSelectionSet, selectionSetByType.ToImmutable(), indexBuilder);
    }

    private void CollectSelections(
        SelectionSetNode selectionSet,
        ITypeDefinition type,
        Context context)
    {
        List<ISelectionNode>? selections = null;

        foreach (var selection in selectionSet.Selections)
        {
            switch (selection)
            {
                case FieldNode fieldNode:
                    selections ??= [];
                    selections.Add(fieldNode);
                    break;

                case InlineFragmentNode inlineFragmentNode:
                    var typeCondition = type;

                    if (inlineFragmentNode.TypeCondition is { Name.Value: { } name })
                    {
                        typeCondition = schema.Types.GetType(name, allowInaccessibleFields: true).AsTypeDefinition();
                    }

                    var hasDirectives = inlineFragmentNode.Directives.Any();

                    if (hasDirectives)
                    {
                        context.FragmentPath.Push(inlineFragmentNode.WithTypeCondition(null));
                    }

                    context.TypePath.Push(typeCondition);

                    CollectSelections(inlineFragmentNode.SelectionSet, typeCondition, context);

                    context.TypePath.Pop();

                    if (hasDirectives)
                    {
                        context.FragmentPath.Pop();
                    }

                    break;
            }
        }

        if (selections is null)
        {
            return;
        }

        var selectionsWithPath = GetSelectionsWithPath(
            context.FragmentPath,
            selections,
            context.SelectionSetIndexBuilder);

        if (type == context.SharedType)
        {
            context.SharedSelections ??= [];
            context.SharedSelections.AddRange(selectionsWithPath);
        }
        else if (type.IsInterfaceType())
        {
            if (context.TryGetParentConcreteType(out var objectType))
            {
                AddSelectionsForConcreteType(context, objectType, selectionsWithPath);
            }
            else
            {
                // The branches are limited to the object types the enclosing selection set can
                // yield, as an interface type condition can be implemented by types that are not
                // possible types of that selection set.
                foreach (var possibleType in schema.GetPossibleTypes(context.SharedType, includeInaccessible: true))
                {
                    AddSelectionsForConcreteType(context, possibleType, selectionsWithPath, cloneSelectionSets: true);
                }
            }
        }
        else if (type is FusionObjectTypeDefinition objectType)
        {
            AddSelectionsForConcreteType(context, objectType, selectionsWithPath);
        }
    }

    /// <summary>
    /// Determines whether the specified object type is a possible type of the enclosing
    /// selection set and satisfies all type conditions on the current type path.
    /// </summary>
    private bool MatchesEnclosingTypeConditions(Context context, FusionObjectTypeDefinition type)
    {
        if (!ContainsType(schema.GetPossibleTypes(context.SharedType, includeInaccessible: true), type))
        {
            return false;
        }

        foreach (var typeCondition in context.TypePath)
        {
            if (!ContainsType(schema.GetPossibleTypes(typeCondition, includeInaccessible: true), type))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ContainsType(
        ImmutableArray<FusionObjectTypeDefinition> possibleTypes,
        FusionObjectTypeDefinition type)
    {
        foreach (var possibleType in possibleTypes)
        {
            if (ReferenceEquals(possibleType, type))
            {
                return true;
            }
        }

        return false;
    }

    private void AddSelectionsForConcreteType(
        Context context,
        FusionObjectTypeDefinition type,
        List<ISelectionNode> selections,
        bool cloneSelectionSets = false)
    {
        if (!MatchesEnclosingTypeConditions(context, type))
        {
            return;
        }

        if (!context.SelectionsByType.TryGetValue(type.Name, out var typeSelections))
        {
            typeSelections = [];
            context.SelectionsByType.Add(type.Name, typeSelections);
        }

        if (cloneSelectionSets)
        {
            foreach (var selection in selections)
            {
                typeSelections.Add(CloneSelection(selection, context.SelectionSetIndexBuilder));
            }
        }
        else
        {
            typeSelections.AddRange(selections);
        }
    }

    private static ISelectionNode CloneSelection(
        ISelectionNode selection,
        SelectionSetIndexBuilder indexBuilder)
    {
        return selection switch
        {
            FieldNode field when field.SelectionSet is not null
                => field.WithSelectionSet(SelectionSetCloner.Clone(field.SelectionSet, indexBuilder)),
            InlineFragmentNode fragment
                => fragment.WithSelectionSet(SelectionSetCloner.Clone(fragment.SelectionSet, indexBuilder)),
            _ => selection
        };
    }

    private static List<ISelectionNode> GetSelectionsWithPath(
        Stack<InlineFragmentNode> fragmentPath,
        List<ISelectionNode> selections,
        SelectionSetIndexBuilder indexBuilder)
    {
        var start = selections;

        foreach (var fragment in fragmentPath)
        {
            var newSelectionSet = new SelectionSetNode(start);

            indexBuilder.RegisterCloned(fragment.SelectionSet, newSelectionSet);

            start = [fragment.WithSelectionSet(newSelectionSet)];
        }

        return start;
    }

    private sealed class Context
    {
        /// <summary>
        /// Gets the selections by type.
        /// The key is the type name and the value the selections for that type.
        /// </summary>
        public Dictionary<string, List<ISelectionNode>> SelectionsByType { get; } = [];

        /// <summary>
        /// Gets the fragment path.
        /// This is pushed to whenever we enter an inline fragment with directives,
        /// in order to preserve those.
        /// </summary>
        public Stack<InlineFragmentNode> FragmentPath { get; } = new();

        /// <summary>
        /// Gets the type path.
        /// This is pushed to whenever we enter an inline fragment with a type condition.
        /// </summary>
        public Stack<ITypeDefinition> TypePath { get; } = new();

        /// <summary>
        /// Gets the shared type.
        /// </summary>
        public required ITypeDefinition SharedType { get; init; }

        /// <summary>
        /// Gets the selections for the <see cref="SharedType" />.
        /// </summary>
        public List<ISelectionNode>? SharedSelections { get; set; }

        public required SelectionSetIndexBuilder SelectionSetIndexBuilder { get; init; }

        public bool TryGetParentConcreteType([NotNullWhen(true)] out FusionObjectTypeDefinition? objectType)
        {
            foreach (var type in TypePath)
            {
                if (type is FusionObjectTypeDefinition obj)
                {
                    objectType = obj;
                    return true;
                }
            }

            objectType = null;
            return false;
        }
    }
}
