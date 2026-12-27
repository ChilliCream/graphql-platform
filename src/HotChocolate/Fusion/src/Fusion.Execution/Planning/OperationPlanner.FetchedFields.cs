using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Types;
using HotChocolate.Fusion.Types.Metadata;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Planning;

public sealed partial class OperationPlanner
{
    /// <summary>
    /// Splits off the lists below a type condition that the lookup schema cannot evaluate, when an
    /// earlier step of that schema already fetches the same list for the enclosing selection and
    /// every field selected on its items can be delivered by a lookup keyed from that step.
    /// The selections below such a list are planned as lookups on its items instead of fetching
    /// the list a second time.
    /// </summary>
    private bool TrySplitFetchedLists(
        OperationWorkItem workItem,
        Lookup lookup,
        ref PlanNode current,
        out SelectionSetNode? remaining,
        [NotNullWhen(true)] out List<OperationWorkItem>? listWorkItems)
    {
        remaining = null;
        listWorkItems = null;
        var path = workItem.SelectionSet.Path;

        if (current.DeferAnchorPath is not null
            || path.IsRoot
            || path[path.Length - 1].Kind is not SelectionPathSegmentKind.InlineFragment
            || workItem.SelectionSet.Type is not FusionComplexTypeDefinition type
            || type.ExistsInSchema(lookup.SchemaName))
        {
            return false;
        }

        var typeStepIds = ImmutableHashSet<int>.Empty;

        foreach (var (step, _, _) in current.GetCandidateSteps(workItem.SelectionSet.Id))
        {
            typeStepIds = typeStepIds.Add(step.Id);
        }

        if (typeStepIds.IsEmpty)
        {
            return false;
        }

        var split = new FetchedListSplit(workItem, current, current.SelectionSetIndex.ToBuilder(), typeStepIds, []);
        var rest = new List<ISelectionNode>();
        var changed = false;

        foreach (var selection in workItem.SelectionSet.Node.Selections)
        {
            if (selection is FieldNode { SelectionSet: not null } field
                && type.Fields.TryGetField(field.Name.Value, allowInaccessibleFields: true, out var fieldDefinition)
                && TryFindFetchedField(current, lookup.SchemaName, path, field) is { } keyStep)
            {
                var kept = SplitFetchedField(split, keyStep, path, field, fieldDefinition, workItem.Conditions);

                if (!ReferenceEquals(kept, field))
                {
                    changed = true;
                }

                if (kept is not null)
                {
                    rest.Add(kept);
                }
            }
            else
            {
                rest.Add(selection);
            }
        }

        if (!changed)
        {
            return false;
        }

        listWorkItems = split.WorkItems;

        if (rest.Count > 0)
        {
            remaining = new SelectionSetNode(rest);
            split.Index.Register(workItem.SelectionSet.Id, remaining);
        }

        current = current with { SelectionSetIndex = split.Index };
        return true;
    }

    /// <summary>
    /// Splits the lists below <paramref name="field"/> that <paramref name="keyStep"/> already
    /// fetches and returns what is left of the field, or null when nothing is left.
    /// A list whose items cannot be delivered by lookups is returned unchanged.
    /// </summary>
    private ISelectionNode? SplitFetchedField(
        FetchedListSplit split,
        OperationPlanStep keyStep,
        SelectionPath parentPath,
        FieldNode field,
        FusionOutputFieldDefinition fieldDefinition,
        ExecutionNodeCondition[] conditions)
    {
        var path = parentPath.AppendField(field.Alias?.Value ?? field.Name.Value);

        if (field.SelectionSet is not { } selectionSet
            || !HasOnlyVariableConditions(field.Directives)
            || fieldDefinition.Type.NamedType() is not FusionComplexTypeDefinition itemType
            || !split.Current.SelectionSetIndex.IsRegistered(selectionSet)
            || FindFetchedSelectionSet(keyStep, path) is not { } fetched)
        {
            return field;
        }

        if (ExtractConditions(field.Directives) is { } fieldConditions)
        {
            conditions = [.. conditions, .. fieldConditions];
        }

        var workItemCount = split.WorkItems.Count;
        var rest = new List<ISelectionNode>();
        var changed = false;

        foreach (var selection in selectionSet.Selections)
        {
            if (selection is FieldNode { SelectionSet: not null } child
                && itemType.Fields.TryGetField(child.Name.Value, allowInaccessibleFields: true, out var childDefinition)
                && FindFetchedField(fetched, child) is not null)
            {
                var kept = SplitFetchedField(split, keyStep, path, child, childDefinition, conditions);

                if (!ReferenceEquals(kept, child))
                {
                    changed = true;
                }

                if (kept is not null)
                {
                    rest.Add(kept);
                }
            }
            else
            {
                rest.Add(selection);
            }
        }

        if (!fieldDefinition.Type.IsListType())
        {
            if (!changed)
            {
                return field;
            }

            if (rest.Count == 0)
            {
                return null;
            }

            var remaining = new SelectionSetNode(rest);
            split.Index.Register(selectionSet, remaining);
            return field.WithSelectionSet(remaining);
        }

        if (rest.Count > 0)
        {
            if (!CanDeliverOnItems(itemType, rest, keyStep.SchemaName!))
            {
                split.WorkItems.RemoveRange(workItemCount, split.WorkItems.Count - workItemCount);
                return WidenFetchedList(split, keyStep.SchemaName!, field, itemType, selectionSet, fetched);
            }

            var itemNode = selectionSet;

            if (changed)
            {
                itemNode = new SelectionSetNode(rest);
                split.Index.Register(selectionSet, itemNode);
            }

            var itemSelectionSet = new SelectionSet(
                split.Index.GetId(selectionSet),
                itemNode,
                itemType,
                path);

            split.WorkItems.Add(new OperationWorkItem(
                OperationWorkItemKind.Lookup,
                itemSelectionSet,
                FromSchema: split.WorkItem.FromSchema)
            {
                Conditions = conditions,
                Dependents = split.WorkItem.Dependents,
                SourceSchemaNodePolicy = split.WorkItem.SourceSchemaNodePolicy,
                ParentDepth = GetOperationStepDepth(split.Current, keyStep.Id),
                KeyProviderStepId = keyStep.Id,
                ProviderStepIds = split.TypeStepIds.Add(keyStep.Id)
            });
        }

        return null;
    }

    /// <summary>
    /// Determines whether each of <paramref name="selections"/> on the items of a list can be
    /// delivered by a lookup for <paramref name="itemType"/> whose key <paramref name="keySchemaName"/> serves.
    /// </summary>
    private bool CanDeliverOnItems(
        FusionComplexTypeDefinition itemType,
        List<ISelectionNode> selections,
        string keySchemaName)
    {
        var lookupSchemas = new HashSet<string>(StringComparer.Ordinal);

        foreach (var lookup in _schema.GetPossibleLookups(itemType))
        {
            if (CanSelect(keySchemaName, itemType, lookup.Requirements, allowRequirements: false))
            {
                lookupSchemas.Add(lookup.SchemaName);
            }
        }

        // A lookup back into the schema of the list delivers everything a second read of the list delivers.
        var canReenter = lookupSchemas.Contains(keySchemaName);

        foreach (var selection in selections)
        {
            if (selection is not FieldNode field)
            {
                return false;
            }

            if (field.Name.Value.Equals(IntrospectionFieldNames.TypeName, StringComparison.Ordinal)
                || (canReenter
                    && itemType.Fields.TryGetField(field.Name.Value, allowInaccessibleFields: true, out var definition)
                    && (definition.Sources.ContainsSchema(keySchemaName)
                        || definition.Sources.Schemas.All(lookupSchemas.Contains))))
            {
                continue;
            }

            var fieldSelection = new SelectionSetNode([field]);

            if (!lookupSchemas.Any(t => CanSelect(t, itemType, fieldSelection, allowRequirements: canReenter)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Determines whether <paramref name="schemaName"/> serves every field of <paramref name="selectionSet"/>
    /// on <paramref name="type"/>, at every depth.
    /// </summary>
    private static bool CanSelect(
        string schemaName,
        FusionComplexTypeDefinition type,
        SelectionSetNode selectionSet,
        bool allowRequirements)
    {
        foreach (var selection in selectionSet.Selections)
        {
            if (selection is not FieldNode field)
            {
                return false;
            }

            if (field.Name.Value.Equals(IntrospectionFieldNames.TypeName, StringComparison.Ordinal))
            {
                continue;
            }

            if (!type.Fields.TryGetField(field.Name.Value, allowInaccessibleFields: true, out var fieldDefinition)
                || !fieldDefinition.Sources.TryGetMember(schemaName, out var source)
                || source.IsExternal
                || (source.Requirements is not null && !allowRequirements))
            {
                return false;
            }

            if (field.SelectionSet is { } childSelectionSet
                && (fieldDefinition.Type.NamedType() is not FusionComplexTypeDefinition childType
                    || !CanSelect(schemaName, childType, childSelectionSet, allowRequirements)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Adds the selections that the earlier read of the list fetches on its items to
    /// <paramref name="field"/>, so that every item of the second read replaces the values of the first.
    /// Returns <paramref name="field"/> unchanged when a field of the earlier read is an object or a list,
    /// or when <paramref name="schemaName"/> cannot serve it by itself.
    /// </summary>
    private static FieldNode WidenFetchedList(
        FetchedListSplit split,
        string schemaName,
        FieldNode field,
        FusionComplexTypeDefinition itemType,
        SelectionSetNode selectionSet,
        SelectionSetNode fetched)
    {
        foreach (var selection in fetched.Selections)
        {
            if (selection is not FieldNode { SelectionSet: null } fetchedField
                || !CanSelect(schemaName, itemType, new SelectionSetNode([fetchedField]), allowRequirements: false)
                || (itemType.Fields.TryGetField(fetchedField.Name.Value, allowInaccessibleFields: true, out var definition)
                    && definition.Type.IsListType()))
            {
                return field;
            }
        }

        var selections = new List<ISelectionNode>(selectionSet.Selections);

        foreach (var selection in fetched.Selections)
        {
            if (!selections.Contains(selection, SyntaxComparer.BySyntax))
            {
                selections.Add(selection);
            }
        }

        if (selections.Count == selectionSet.Selections.Count)
        {
            return field;
        }

        var widened = new SelectionSetNode(selections);
        split.Index.Register(selectionSet, widened);
        return field.WithSelectionSet(widened);
    }

    private static bool HasOnlyVariableConditions(IReadOnlyList<DirectiveNode> directives)
    {
        foreach (var directive in directives)
        {
            if (directive.Name.Value is not ("skip" or "include")
                || directive.Arguments is not [{ Value: VariableNode }])
            {
                return false;
            }
        }

        return true;
    }

    private OperationPlanStep? TryFindFetchedField(
        PlanNode current,
        string schemaName,
        SelectionPath path,
        FieldNode field)
    {
        foreach (var planStep in current.Steps)
        {
            if (planStep is OperationPlanStep step
                && schemaName.Equals(step.SchemaName, StringComparison.Ordinal)
                && step.Target.IsParentOfOrSame(path)
                && FindFetchedSelectionSet(step, path) is { } parent
                && FindFetchedField(parent, field) is not null)
            {
                return step;
            }
        }

        return null;
    }

    private static FieldNode? FindFetchedField(SelectionSetNode parent, FieldNode field)
    {
        foreach (var selection in parent.Selections)
        {
            if (selection is FieldNode { SelectionSet: not null, Directives.Count: 0 } fetched
                && SyntaxComparer.BySyntax.Equals(fetched.Name, field.Name)
                && SyntaxComparer.BySyntax.Equals(fetched.Alias, field.Alias)
                && fetched.Arguments.SequenceEqual(field.Arguments, SyntaxComparer.BySyntax))
            {
                return fetched;
            }
        }

        return null;
    }

    /// <summary>
    /// Gets the selection set of <paramref name="step"/> at <paramref name="path"/>, passing over
    /// type conditions that the step cannot select because its schema does not define the type.
    /// </summary>
    private SelectionSetNode? FindFetchedSelectionSet(OperationPlanStep step, SelectionPath path)
    {
        var current = step.Definition.SelectionSet;

        if (step.Lookup is not null)
        {
            if (current.Selections is not [FieldNode { SelectionSet: { } lookupSelectionSet }])
            {
                return null;
            }

            current = lookupSelectionSet;
        }

        var relativePath = path.RelativeTo(step.Target);

        for (var i = 0; i < relativePath.Length; i++)
        {
            var segment = relativePath[i];
            SelectionSetNode? next = null;

            foreach (var selection in current.Selections)
            {
                if (segment.Kind is SelectionPathSegmentKind.Field
                    && selection is FieldNode { SelectionSet: { } child, Directives.Count: 0 } field
                    && (field.Alias?.Value ?? field.Name.Value).Equals(segment.Name, StringComparison.Ordinal))
                {
                    next = child;
                    break;
                }

                if (segment.Kind is SelectionPathSegmentKind.InlineFragment
                    && selection is InlineFragmentNode { Directives.Count: 0 } fragment
                    && fragment.TypeCondition?.Name.Value.Equals(segment.Name, StringComparison.Ordinal) == true)
                {
                    next = fragment.SelectionSet;
                    break;
                }
            }

            if (next is null
                && segment.Kind is SelectionPathSegmentKind.InlineFragment
                && _schema.Types.TryGetType(segment.Name, allowInaccessibleFields: true, out var typeCondition)
                && !typeCondition.ExistsInSchema(step.SchemaName!))
            {
                continue;
            }

            if (next is null)
            {
                return null;
            }

            current = next;
        }

        return current;
    }

    private void PlanLookupFromProviders(
        OperationWorkItem workItem,
        Lookup lookup,
        ImmutableHashSet<int> providerStepIds,
        PlanNode current,
        Backlog backlog,
        PlanQueue possiblePlans)
    {
        var depthUpdates = CreateDependencyDepthUpdates(current);
        var stepId = current.Steps.NextId();
        var steps = current.Steps;

        // The key is read from the list that the key provider step already fetches.
        var keyStep = (OperationPlanStep)steps.ById(workItem.KeyProviderStepId!.Value)!;

        if (workItem.SelectionSet.Type is not FusionComplexTypeDefinition itemType
            || !CanSelect(keyStep.SchemaName!, itemType, lookup.Requirements, allowRequirements: false)
            || FindFetchedSelectionSet(keyStep, workItem.SelectionSet.Path) is not { } fetched)
        {
            return;
        }

        if (!ContainsAllSelections(lookup.Requirements, fetched))
        {
            var index = current.SelectionSetIndex.ToBuilder();
            var fetchedId = index.GetId(fetched);
            var requirements = CloneIfRegistered(lookup.Requirements, index);
            index.Register(fetchedId, requirements);
            var operation = InlineSelections(
                keyStep.Definition,
                index,
                workItem.SelectionSet.Type,
                fetchedId,
                requirements);
            steps = steps.SetById(keyStep with
            {
                Definition = operation,
                SelectionSets = SelectionSetIndexer.CreateIdSet(operation.SelectionSet, index)
            });
            var internalOperation = InlineSelectionsIntoOverallOperation(
                current.InternalOperationDefinition,
                index,
                workItem.SelectionSet.Type,
                fetchedId,
                requirements);
            current = current with { SelectionSetIndex = index, InternalOperationDefinition = internalOperation };
        }

        foreach (var providerStepId in providerStepIds)
        {
            var provider = (OperationPlanStep)steps.ById(providerStepId)!;
            steps = steps.SetById(provider with { Dependents = provider.Dependents.Add(stepId) });
            depthUpdates?.Add((providerStepId, stepId));
        }

        PlanSelections(workItem, current with { Steps = steps }, lookup, backlog, possiblePlans, depthUpdates);
    }

    /// <summary>
    /// The lookup work item being split, the plan it is split against, the steps that deliver the
    /// type of the lookup target, and the work items created for the split lists.
    /// </summary>
    private sealed record FetchedListSplit(
        OperationWorkItem WorkItem,
        PlanNode Current,
        SelectionSetIndexBuilder Index,
        ImmutableHashSet<int> TypeStepIds,
        List<OperationWorkItem> WorkItems);
}
