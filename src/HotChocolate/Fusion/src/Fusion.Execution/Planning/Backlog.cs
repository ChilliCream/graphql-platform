using System.Collections.Immutable;
using HotChocolate.Fusion.Planning.Partitioners;

namespace HotChocolate.Fusion.Planning;

/// <summary>
/// An immutable backlog of work items paired with cost tracking.
/// Every push and pop keeps the cost in sync with the stack,
/// so branch scoring stays O(1) per transition.
/// </summary>
internal readonly struct Backlog(
    ImmutableStack<WorkItem> items,
    BacklogCost cost,
    LookupOperationBoundCache? lookupBounds)
{
    private readonly ImmutableStack<WorkItem> _items = items;

    public static Backlog Empty { get; } = new([], BacklogCost.Empty, null);

    public static Backlog Create(LookupOperationBoundCache lookupBounds)
        => new([], BacklogCost.Empty, lookupBounds);

    /// <summary>
    /// The cost tracking state for all items in this backlog.
    /// </summary>
    public BacklogCost Cost { get; } = cost;

    /// <summary>
    /// Whether this backlog has no work items left.
    /// </summary>
    public bool IsEmpty => _items.IsEmpty;

    /// <summary>
    /// Returns the next work item without removing it.
    /// </summary>
    public WorkItem Peek() => _items.Peek();

    public bool HasSameItems(Backlog other) => ReferenceEquals(_items, other._items);

    /// <summary>
    /// Pushes a work item and updates cost tracking.
    /// </summary>
    public Backlog Push(WorkItem workItem)
    {
        var cost = PlannerCostEstimator.AddWorkItemCost(Cost, workItem, lookupBounds);
        return new Backlog(_items.Push(workItem), cost, lookupBounds);
    }

    /// <summary>
    /// Pops the next work item and updates cost tracking.
    /// </summary>
    public Backlog Pop(out WorkItem workItem)
    {
        var items = _items.Pop(out workItem);
        var cost = PlannerCostEstimator.RemoveWorkItemCost(Cost, workItem, lookupBounds);
        return new Backlog(items, cost, lookupBounds);
    }

    public Backlog UpdateKeyProviderDepths(ImmutableDictionary<int, int> depths)
    {
        var updated = new Backlog([], BacklogCost.Empty, lookupBounds);
        foreach (var item in _items.Reverse())
        {
            updated = updated.Push(
                item.KeyProviderStepId is { } providerId
                    && depths.TryGetValue(providerId, out var depth)
                    && depth != item.ParentDepth
                        ? item with { ParentDepth = depth }
                        : item);
        }

        return updated;
    }

    public Backlog BindSourceSchemaNodeCandidate(int candidateGroupId, string schemaName)
    {
        var workItems = _items.ToArray();
        var items = ImmutableStack<WorkItem>.Empty;

        for (var i = workItems.Length - 1; i >= 0; i--)
        {
            var workItem = workItems[i];
            if (workItem.SourceSchemaNodePolicy is { CandidateGroupId: { } groupId } policy
                && groupId == candidateGroupId)
            {
                workItem = workItem with
                {
                    SourceSchemaNodePolicy = policy.BindCandidate(schemaName)
                };
            }

            items = items.Push(workItem);
        }

        return new Backlog(items, Cost, lookupBounds);
    }

    /// <summary>
    /// Pushes work items for unresolvable selection sets that need
    /// their own operation steps on other schemas.
    /// </summary>
    public Backlog PushUnresolvable(
        ImmutableStack<ConditionedSelectionSet> unresolvable,
        string fromSchema,
        int parentDepth,
        ImmutableHashSet<int>? dependents = null,
        bool allowSourceSchemaReentry = false,
        SourceSchemaNodePlanningPolicy? sourceSchemaNodePolicy = null,
        OperationWorkItem? sibling = null,
        int? keyProviderStepId = null)
    {
        if (unresolvable.IsEmpty)
        {
            return this;
        }

        var backlog = this;

        foreach (var entry in unresolvable.Reverse())
        {
            var selectionSet = entry.SelectionSet;
            var siblingOrigin = sibling is not null
                && selectionSet.Id == sibling.SelectionSet.Id
                && selectionSet.Path.Equals(sibling.SelectionSet.Path)
                    ? sibling
                    : null;
            var workItem = new OperationWorkItem(
                selectionSet.Path.IsRoot
                    ? OperationWorkItemKind.Root
                    : OperationWorkItemKind.Lookup,
                selectionSet,
                FromSchema: fromSchema)
            {
                ParentDepth = siblingOrigin?.ParentDepth ?? parentDepth,
                KeyProviderStepId = siblingOrigin is null ? keyProviderStepId : siblingOrigin.KeyProviderStepId,
                ProviderStepIds = siblingOrigin?.ProviderStepIds,
                Conditions = siblingOrigin?.ProviderStepIds is null
                    ? entry.Conditions
                    : [.. siblingOrigin.Conditions, .. entry.Conditions],
                Dependents = dependents ?? [],
                AllowSourceSchemaReentry = allowSourceSchemaReentry,
                SourceSchemaNodePolicy = sourceSchemaNodePolicy
            };
            backlog = backlog.Push(workItem);
        }

        return backlog;
    }

    /// <summary>
    /// Pushes work items for fields that have requirements
    /// which may need lookup steps to satisfy.
    /// </summary>
    /// <param name="fieldsWithRequirements">The fields that have requirements.</param>
    /// <param name="consumer">The owner of the fields.</param>
    /// <param name="dependents">The steps that need the data of the fields.</param>
    /// <param name="parentDepth">The depth of the step that produced the fields.</param>
    /// <param name="sourceSchemaNodePolicy">The source schema node planning policy, or null.</param>
    /// <param name="keyProviderStepId">The projected key provider step, if known.</param>
    public Backlog PushRequirements(
        ImmutableStack<ConditionedFieldSelection> fieldsWithRequirements,
        RequirementConsumer consumer,
        ImmutableHashSet<int> dependents,
        int parentDepth,
        SourceSchemaNodePlanningPolicy? sourceSchemaNodePolicy = null,
        int? keyProviderStepId = null)
    {
        if (fieldsWithRequirements.IsEmpty)
        {
            return this;
        }

        var backlog = this;

        foreach (var entry in fieldsWithRequirements.Reverse())
        {
            var workItem = new FieldRequirementWorkItem(entry.FieldSelection, consumer)
            {
                Dependents = dependents,
                KeyProviderStepId = keyProviderStepId,
                ParentDepth = parentDepth,
                Conditions = entry.Conditions,
                SourceSchemaNodePolicy = sourceSchemaNodePolicy
            };
            backlog = backlog.Push(workItem);
        }

        return backlog;
    }
}
