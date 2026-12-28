using HotChocolate.Execution;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types;
using static HotChocolate.Fusion.Planning.SelectionPathWalker;

namespace HotChocolate.Fusion.Planning;

internal static class LookupPathSearch
{
    /// <summary>
    /// For the given selection set on the <paramref name="workItem"/> we check if we are able
    /// to walk up the path of the selection set to find other types we can lookup on the given
    /// <paramref name="schemaName"/> or whether the entire path can be reused up until the root.
    /// </summary>
    internal static IEnumerable<(OperationWorkItem WorkItem, double Cost, ISelectionSetIndex SelectionSetIndex)>
        GetPossibleLookupsThroughPath(
            PlanNode planNodeTemplate,
            OperationWorkItem workItem,
            string schemaName,
            FusionSchemaDefinition compositeSchema)
    {
        var selectionSet = workItem.SelectionSet;

        if (selectionSet.Path.IsRoot)
        {
            yield break;
        }

        var pathSegments = SelectionPathWalker.ReverseSelectionPath(
            planNodeTemplate.InternalOperationDefinition,
            selectionSet.Path,
            compositeSchema,
            planNodeTemplate.SelectionSetIndex,
            selectionSet.Id);

        if (pathSegments is null)
        {
            yield break;
        }

        var selectionSetIndexBuilder = planNodeTemplate.SelectionSetIndex.ToBuilder();
        var path = selectionSet.Path;
        var segmentLength = path.Length;
        var finalSelectionSet = selectionSet.Node;
        var fieldsMovedUp = 0;
        var viewerFallbackToQueryRoot = false;

        while (pathSegments.TryPop(out var pathSegment))
        {
            if (pathSegment is FieldSelectionSegment fieldSegment)
            {
                if (!compositeSchema.TryGetFieldResolution(
                        fieldSegment.Field.DeclaringType,
                        fieldSegment.Field.Name,
                        out var fieldResolution)
                    || !fieldResolution.ContainsSchema(schemaName))
                {
                    if (planNodeTemplate.OperationDefinition.Operation != OperationType.Query
                        && ViewerConvention.IsViewerFieldSelection(fieldSegment.Node)
                        && ViewerConvention.HasViewerQueryRoot(schemaName, compositeSchema))
                    {
                        finalSelectionSet = new SelectionSetNode(
                            [fieldSegment.Node.WithSelectionSet(finalSelectionSet)]);
                        selectionSetIndexBuilder.Register(
                            planNodeTemplate.InternalOperationDefinition.SelectionSet,
                            finalSelectionSet);
                        fieldsMovedUp++;
                        viewerFallbackToQueryRoot = true;
                        break;
                    }

                    yield break;
                }

                finalSelectionSet = new SelectionSetNode(
                    [fieldSegment.Node.WithSelectionSet(finalSelectionSet)]);

                fieldsMovedUp++;
            }
            else if (pathSegment is InlineFragmentSegment inlineFragmentSegment)
            {
                if (inlineFragmentSegment.TypeCondition is { } typeCondition
                    && !typeCondition.ExistsInSchema(schemaName))
                {
                    yield break;
                }

                finalSelectionSet = new SelectionSetNode(
                    [inlineFragmentSegment.Node.WithSelectionSet(finalSelectionSet)]);
            }

            if (pathSegment is not InlineFragmentSegment { TypeCondition: null })
            {
                segmentLength--;
            }

            if (pathSegments.TryPeek(out var parentPathSegment))
            {
                var parentSelectionSetId = parentPathSegment switch
                {
                    FieldSelectionSegment f => selectionSetIndexBuilder.GetId(f.Node.SelectionSet!),
                    InlineFragmentSegment f => f.SelectionSetId
                        ?? selectionSetIndexBuilder.GetId(f.Node.SelectionSet),
                    _ => throw new InvalidOperationException(
                        "Expected parent selection to either be field or inline fragment")
                };

                selectionSetIndexBuilder.Register(parentSelectionSetId, finalSelectionSet);

                var parentType = parentPathSegment switch
                {
                    FieldSelectionSegment f => f.Field.Type.NamedType<IOutputTypeDefinition>(),
                    InlineFragmentSegment f => f.TypeCondition,
                    _ => null
                };

                if (parentType?.ExistsInSchema(schemaName) == true)
                {
                    foreach (var lookup in compositeSchema
                        .GetPossibleLookupsOrdered(parentType, schemaName))
                    {
                        var newSelectionSet = new SelectionSet(
                            selectionSetIndexBuilder.GetId(finalSelectionSet),
                            finalSelectionSet,
                            parentType,
                            path.Slice(segmentLength));

                        var newWorkItem = workItem with { SelectionSet = newSelectionSet, Lookup = lookup };

                        yield return (newWorkItem, fieldsMovedUp, selectionSetIndexBuilder);
                    }
                }
            }
            else
            {
                selectionSetIndexBuilder.Register(
                    planNodeTemplate.InternalOperationDefinition.SelectionSet,
                    finalSelectionSet);
            }
        }

        // For mutations/subscriptions we generally avoid query-root fallback to prevent
        // duplicate root operations. The viewer convention is the one supported exception,
        // because cross-subgraph viewer fields are resolved via Query.viewer.
        if (planNodeTemplate.OperationDefinition.Operation != OperationType.Query
            && !ViewerConvention.IsViewerRootSelection(finalSelectionSet))
        {
            yield break;
        }

        var newRootSelectionSet = new SelectionSet(
            selectionSetIndexBuilder.GetId(finalSelectionSet),
            finalSelectionSet,
            compositeSchema.QueryType,
            viewerFallbackToQueryRoot ? selectionSet.Path : SelectionPath.Root);

        var newRootWorkItem = workItem with { Kind = OperationWorkItemKind.Root, SelectionSet = newRootSelectionSet };

        yield return (newRootWorkItem, fieldsMovedUp, selectionSetIndexBuilder);
    }
}
