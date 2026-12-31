using System.Collections.Immutable;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Planning;

/// <summary>
/// Splits an operation with <c>@defer</c> directives into a main operation and
/// incremental plan operations keyed by effective delivery group sets.
/// Fields shared by sibling deferred fragments belong to one incremental plan
/// keyed by the delivery groups that apply to that field.
/// </summary>
internal sealed class DeferOperationRewriter
{
    /// <summary>
    /// A <c>__typename</c> placeholder that keeps a selection set valid when all of its
    /// fields are deferred. The <c>fusion__empty</c> directive marks it as synthetic,
    /// as opposed to a <c>__typename</c> the client selected.
    /// </summary>
    private static readonly FieldNode s_placeholderTypeNameField =
        new(
            null,
            new NameNode(IntrospectionFieldNames.TypeName),
            null,
            [new DirectiveNode("fusion__empty")],
            ImmutableArray<ArgumentNode>.Empty,
            null);

    private readonly bool _inlineUnlabeledNestedDefers;

    internal DeferOperationRewriter(bool inlineUnlabeledNestedDefers = true)
    {
        _inlineUnlabeledNestedDefers = inlineUnlabeledNestedDefers;
    }

    /// <summary>
    /// Determines whether the operation contains any <c>@defer</c> directives.
    /// </summary>
    public static bool HasDeferDirective(OperationDefinitionNode operation)
    {
        return HasDeferInSelectionSet(operation.SelectionSet);

        static bool HasDeferInSelectionSet(SelectionSetNode selectionSet)
        {
            for (var i = 0; i < selectionSet.Selections.Count; i++)
            {
                var selection = selectionSet.Selections[i];

                if (selection is InlineFragmentNode inlineFragment)
                {
                    if (HasDeferDirective(inlineFragment))
                    {
                        return true;
                    }

                    if (HasDeferInSelectionSet(inlineFragment.SelectionSet))
                    {
                        return true;
                    }
                }
                else if (selection is FragmentSpreadNode fragmentSpread)
                {
                    if (HasDeferDirectiveOnSpread(fragmentSpread))
                    {
                        return true;
                    }
                }
                else if (selection is FieldNode { SelectionSet: not null } field)
                {
                    if (HasDeferInSelectionSet(field.SelectionSet))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        static bool HasDeferDirectiveOnSpread(FragmentSpreadNode node)
        {
            for (var i = 0; i < node.Directives.Count; i++)
            {
                if (node.Directives[i].Name.Value.Equals(
                    DirectiveNames.Defer.Name,
                    StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Splits the given operation at <c>@defer</c> boundaries using the
    /// <see cref="DeliveryGroup"/> topology produced by
    /// <see cref="DeferPartitioner"/>. The output contains the main operation
    /// plus incremental plan operations for deferred delivery group sets.
    /// Sibling <c>@defer</c> fragments that share a field collapse into a
    /// single incremental plan keyed by the groups that apply to that field.
    /// </summary>
    /// <param name="operation">The operation definition that may contain @defer directives.</param>
    /// <param name="partitioning">The <see cref="DeferPartitioner"/> output for <paramref name="operation"/>.</param>
    public DeferSplitResult Split(
        OperationDefinitionNode operation,
        DeferPartitioningResult partitioning)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(partitioning);

        var occurrences = DeferOccurrenceCollector.Collect(
            operation,
            partitioning.ByFragment,
            _inlineUnlabeledNestedDefers);

        var effectiveSetByLocation = DeferEffectiveSetResolver.Resolve(occurrences);

        var mainOperation = BuildMainOperation(operation, partitioning.ByFragment);

        if (partitioning.AllDeliveryGroups.IsEmpty)
        {
            return new DeferSplitResult(mainOperation, []);
        }

        var incrementalPlanDescriptors = BuildIncrementalPlanOperations(operation, occurrences, effectiveSetByLocation);

        return new DeferSplitResult(mainOperation, incrementalPlanDescriptors);
    }

    private static ImmutableArray<IncrementalPlanDescriptor> BuildIncrementalPlanOperations(
        OperationDefinitionNode operation,
        List<FieldOccurrence> occurrences,
        Dictionary<FieldLocation, DeliveryGroupSetKey> effectiveSetByLocation)
    {
        // Bucket occurrences by effective delivery group set. The key is sorted
        // by DeliveryGroup ID so the order is stable.
        var buckets = new Dictionary<DeliveryGroupSetKey, IncrementalPlanBucket>();

        foreach (var occurrence in occurrences)
        {
            var key = effectiveSetByLocation[new FieldLocation(occurrence.ParentPath, occurrence.ResponseName)];

            if (key.IsEmpty)
            {
                continue;
            }

            if (!buckets.TryGetValue(key, out var bucket))
            {
                bucket = new IncrementalPlanBucket(key);
                buckets[key] = bucket;
            }

            bucket.Add(occurrence);
        }

        if (buckets.Count == 0)
        {
            return [];
        }

        // Synthesize one OperationDefinitionNode per bucket. The output is a
        // query operation rooted at Query, with the wrapping path fields
        // looked up in the original AST so arguments, aliases and directives
        // are preserved. Buckets are ordered by DeliveryGroup ID for stable
        // output.
        var ordered = buckets.Values.ToList();
        ordered.Sort(static (a, b) => a.Key.CompareTo(b.Key));

        var incrementalPlanDescriptors = ImmutableArray.CreateBuilder<IncrementalPlanDescriptor>(ordered.Count);
        var descriptorByKey = new Dictionary<DeliveryGroupSetKey, IncrementalPlanDescriptor>(ordered.Count);

        foreach (var bucket in ordered)
        {
            var incrementalPlanOperation = BuildIncrementalPlanOperation(operation, bucket);
            var path = DeterminePath(bucket.Key);
            var parent = ResolveParentDescriptor(bucket.Key, descriptorByKey);
            var descriptor = new IncrementalPlanDescriptor(
                deliveryGroupSet: bucket.Key.Items,
                operation: incrementalPlanOperation,
                path: path,
                parent: parent);

            descriptorByKey[bucket.Key] = descriptor;
            incrementalPlanDescriptors.Add(descriptor);
        }

        return incrementalPlanDescriptors.ToImmutable();
    }

    /// <summary>
    /// Removes every <c>@defer</c> directive from the operation and keeps the fragments it was on.
    /// </summary>
    /// <param name="operation">The operation definition that may contain @defer directives.</param>
    public static OperationDefinitionNode RemoveDeferDirectives(OperationDefinitionNode operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        return operation.WithSelectionSet(RemoveDeferDirectives(operation.SelectionSet));
    }

    private static SelectionSetNode RemoveDeferDirectives(SelectionSetNode selectionSet)
    {
        var selections = new ISelectionNode[selectionSet.Selections.Count];

        for (var i = 0; i < selectionSet.Selections.Count; i++)
        {
            selections[i] = selectionSet.Selections[i] switch
            {
                InlineFragmentNode inlineFragment
                    => StripDeferDirective(inlineFragment)
                        .WithSelectionSet(RemoveDeferDirectives(inlineFragment.SelectionSet)),
                FragmentSpreadNode fragmentSpread
                    => fragmentSpread.WithDirectives(RemoveDeferDirective(fragmentSpread.Directives)),
                FieldNode { SelectionSet: not null } field
                    => field.WithSelectionSet(RemoveDeferDirectives(field.SelectionSet)),
                var selection => selection
            };
        }

        return selectionSet.WithSelections(selections);
    }

    private OperationDefinitionNode BuildMainOperation(
        OperationDefinitionNode operation,
        IReadOnlyDictionary<InlineFragmentNode, DeliveryGroup> byFragment)
    {
        var newRoot = StripDeferFromSelectionSet(operation.SelectionSet, byFragment);
        return operation.WithSelectionSet(newRoot);
    }

    private static SelectionSetNode StripDeferFromSelectionSet(
        SelectionSetNode selectionSet,
        IReadOnlyDictionary<InlineFragmentNode, DeliveryGroup> byFragment)
    {
        var selections = new List<ISelectionNode>(selectionSet.Selections.Count);
        var modified = false;

        for (var i = 0; i < selectionSet.Selections.Count; i++)
        {
            var selection = selectionSet.Selections[i];

            if (selection is InlineFragmentNode inlineFragment
                && byFragment.TryGetValue(inlineFragment, out var usage))
            {
                // The main operation never keeps @defer fragments: all
                // deferred fields go through their incremental plan. For a conditional
                // @defer(if: $variable) we still keep a @skip(if: $variable)
                // guarded inline copy so the variable-off runtime path
                // fetches the fields eagerly.
                if (usage.IfVariable is not null)
                {
                    var skipDirective = new DirectiveNode(
                        null,
                        new NameNode("skip"),
                        [
                            new ArgumentNode(
                                null,
                                new NameNode("if"),
                                new VariableNode(new NameNode(usage.IfVariable)))
                        ]);

                    var stripped = StripDeferDirective(inlineFragment);
                    var nested = StripDeferFromSelectionSet(stripped.SelectionSet, byFragment);

                    if (!ReferenceEquals(nested, stripped.SelectionSet))
                    {
                        stripped = stripped.WithSelectionSet(nested);
                    }

                    selections.Add(stripped.WithDirectives([.. stripped.Directives, skipDirective]));
                }

                modified = true;
                continue;
            }

            if (selection is InlineFragmentNode nonDeferFragment)
            {
                var nestedInner = StripDeferFromSelectionSet(nonDeferFragment.SelectionSet, byFragment);

                if (!ReferenceEquals(nestedInner, nonDeferFragment.SelectionSet))
                {
                    nonDeferFragment = nonDeferFragment.WithSelectionSet(nestedInner);
                    modified = true;
                }

                selections.Add(nonDeferFragment);
                continue;
            }

            if (selection is FieldNode fieldNode && fieldNode.SelectionSet is not null)
            {
                var childInner = StripDeferFromSelectionSet(fieldNode.SelectionSet, byFragment);

                if (!ReferenceEquals(childInner, fieldNode.SelectionSet))
                {
                    fieldNode = fieldNode.WithSelectionSet(childInner);
                    modified = true;
                }

                selections.Add(fieldNode);
                continue;
            }

            selections.Add(selection);
        }

        if (!modified)
        {
            return selectionSet;
        }

        if (selections.Count == 0)
        {
            selections.Add(s_placeholderTypeNameField);
        }

        return new SelectionSetNode(selections);
    }

    private static OperationDefinitionNode BuildIncrementalPlanOperation(
        OperationDefinitionNode rootOperation,
        IncrementalPlanBucket bucket)
    {
        // Build a tree of PathNodes keyed by FieldPathSegment. Each leaf
        // carries the FieldNodes (per optional type condition) contributed
        // by the bucket at that path. We resolve each wrapping path field
        // against the original AST so arguments and aliases survive.
        var root = new PathNode();

        foreach (var occurrence in bucket.Occurrences)
        {
            var node = root;
            for (var i = 0; i < occurrence.ParentPath.Length; i++)
            {
                var segment = occurrence.ParentPath[i];
                node = node.GetOrAddChild(segment);
            }

            node.AddContribution(occurrence.ResponseName, occurrence.FieldNode, occurrence.TypeCondition);
        }

        var rootSelectionSet = BuildSelectionSetFromPathNode(
            root,
            rootOperation.SelectionSet,
            parentPath: []);

        var usedVariables = new HashSet<string>(StringComparer.Ordinal);
        CollectUsedVariables(rootSelectionSet, usedVariables);

        var variableDefinitions = rootOperation.VariableDefinitions;

        if (usedVariables.Count == 0)
        {
            variableDefinitions = [];
        }
        else
        {
            var kept = new List<VariableDefinitionNode>(usedVariables.Count);

            foreach (var variableDefinition in rootOperation.VariableDefinitions)
            {
                if (usedVariables.Contains(variableDefinition.Variable.Name.Value))
                {
                    kept.Add(variableDefinition);
                }
            }

            if (kept.Count != rootOperation.VariableDefinitions.Count)
            {
                variableDefinitions = kept;
            }
        }

        // The incremental plan operation keeps the root operation's own type (Query,
        // Mutation, or Subscription); it serves only as a result skeleton for
        // BuildIncrementalPlans and OperationPlanExecutor.CreateDeliveryPath.
        return rootOperation
            .WithDirectives([])
            .WithVariableDefinitions(variableDefinitions)
            .WithSelectionSet(rootSelectionSet);
    }

    /// <summary>
    /// Collects the names of all variables referenced by field arguments and
    /// directives within <paramref name="selectionSet"/>.
    /// </summary>
    private static void CollectUsedVariables(SelectionSetNode selectionSet, HashSet<string> usedVariables)
    {
        for (var i = 0; i < selectionSet.Selections.Count; i++)
        {
            switch (selectionSet.Selections[i])
            {
                case FieldNode field:
                    CollectUsedVariables(field.Arguments, usedVariables);
                    CollectUsedVariables(field.Directives, usedVariables);

                    if (field.SelectionSet is not null)
                    {
                        CollectUsedVariables(field.SelectionSet, usedVariables);
                    }

                    break;

                case InlineFragmentNode inlineFragment:
                    CollectUsedVariables(inlineFragment.Directives, usedVariables);
                    CollectUsedVariables(inlineFragment.SelectionSet, usedVariables);
                    break;

                case FragmentSpreadNode fragmentSpread:
                    CollectUsedVariables(fragmentSpread.Directives, usedVariables);
                    break;
            }
        }
    }

    private static void CollectUsedVariables(
        IReadOnlyList<DirectiveNode> directives,
        HashSet<string> usedVariables)
    {
        for (var i = 0; i < directives.Count; i++)
        {
            CollectUsedVariables(directives[i].Arguments, usedVariables);
        }
    }

    private static void CollectUsedVariables(
        IReadOnlyList<ArgumentNode> arguments,
        HashSet<string> usedVariables)
    {
        for (var i = 0; i < arguments.Count; i++)
        {
            CollectUsedVariables(arguments[i].Value, usedVariables);
        }
    }

    private static void CollectUsedVariables(IValueNode value, HashSet<string> usedVariables)
    {
        switch (value)
        {
            case VariableNode variable:
                usedVariables.Add(variable.Name.Value);
                break;

            case ListValueNode listValue:
                for (var i = 0; i < listValue.Items.Count; i++)
                {
                    CollectUsedVariables(listValue.Items[i], usedVariables);
                }

                break;

            case ObjectValueNode objectValue:
                for (var i = 0; i < objectValue.Fields.Count; i++)
                {
                    CollectUsedVariables(objectValue.Fields[i].Value, usedVariables);
                }

                break;
        }
    }

    private static SelectionSetNode BuildSelectionSetFromPathNode(
        PathNode node,
        SelectionSetNode originalSelectionSet,
        ImmutableArray<FieldPathSegment> parentPath)
    {
        var selections = new List<ISelectionNode>();

        // Leaf contributions at this path. Group by type condition name so
        // each `on Type` wrapping is emitted once. The same response name
        // may be contributed by multiple sibling @defer fragments; we only
        // keep the first to avoid duplicate selections in the subgraph
        // request.
        if (node.Contributions.Count > 0)
        {
            var unconditional = new List<FieldNode>();
            var byTypeCondition = new Dictionary<string, (NamedTypeNode Node, List<FieldNode> Fields)>(
                StringComparer.Ordinal);
            var seen = new HashSet<(string? TypeCondition, string ResponseName)>();

            foreach (var contribution in node.Contributions)
            {
                var discriminator = (contribution.TypeCondition?.Name.Value, contribution.ResponseName);
                if (!seen.Add(discriminator))
                {
                    continue;
                }

                if (contribution.TypeCondition is null)
                {
                    unconditional.Add(contribution.FieldNode);
                }
                else
                {
                    var typeName = contribution.TypeCondition.Name.Value;
                    if (!byTypeCondition.TryGetValue(typeName, out var bucketEntry))
                    {
                        bucketEntry = (contribution.TypeCondition, []);
                        byTypeCondition[typeName] = bucketEntry;
                    }

                    bucketEntry.Fields.Add(contribution.FieldNode);
                }
            }

            selections.AddRange(unconditional);

            foreach (var (_, bucketEntry) in byTypeCondition)
            {
                selections.Add(new InlineFragmentNode(
                    null,
                    bucketEntry.Node,
                    [],
                    new SelectionSetNode(bucketEntry.Fields.ToArray<ISelectionNode>())));
            }
        }

        // Child path nodes: wrap in the original field node (preserving
        // name/alias/arguments/directives) so the incremental plan operation is a
        // syntactically valid query against the root schema.
        foreach (var (segment, childNode) in node.Children)
        {
            var wrappingField = ResolveWrappingField(originalSelectionSet, segment, activeTypeCondition: null)
                ?? throw new InvalidOperationException(
                    $"Unable to resolve wrapping field for '{segment.ResponseName}' at path '{FormatPath(parentPath)}'.");

            var childSelectionSet = wrappingField.SelectionSet
                ?? throw new InvalidOperationException(
                    $"Wrapping field '{segment.ResponseName}' at path '{FormatPath(parentPath)}' has no selection set.");

            var childParentPath = parentPath.Add(segment);
            var nestedSelectionSet = BuildSelectionSetFromPathNode(childNode, childSelectionSet, childParentPath);

            var childField = new FieldNode(
                null,
                wrappingField.Name,
                wrappingField.Alias,
                wrappingField.Directives,
                wrappingField.Arguments,
                nestedSelectionSet);

            // A composite field selected under a type condition is re-wrapped in
            // an `... on Type` inline fragment so the reconstructed operation stays
            // valid when its enclosing field returns an abstract type.
            if (segment.TypeCondition is { } typeConditionName)
            {
                selections.Add(new InlineFragmentNode(
                    null,
                    new NamedTypeNode(typeConditionName),
                    [],
                    new SelectionSetNode([childField])));
            }
            else
            {
                selections.Add(childField);
            }
        }

        if (selections.Count == 0)
        {
            selections.Add(s_placeholderTypeNameField);
        }

        return new SelectionSetNode(selections);
    }

    private static FieldNode? ResolveWrappingField(
        SelectionSetNode selectionSet,
        FieldPathSegment segment,
        string? activeTypeCondition)
    {
        // The segment records the type condition that was active when the field
        // was collected. Sibling type-condition branches can reuse the same
        // response name for divergent composite selections, so the wrapping
        // field is only a match when the type condition it sits under matches
        // the one recorded on the segment. Matching by response name alone would
        // resolve against the wrong branch and drop its nested selections.
        for (var i = 0; i < selectionSet.Selections.Count; i++)
        {
            var selection = selectionSet.Selections[i];

            if (selection is FieldNode field)
            {
                var responseName = field.Alias?.Value ?? field.Name.Value;

                if (responseName.Equals(segment.ResponseName, StringComparison.Ordinal)
                    && string.Equals(activeTypeCondition, segment.TypeCondition, StringComparison.Ordinal))
                {
                    return field;
                }
            }

            if (selection is InlineFragmentNode inline)
            {
                var nestedTypeCondition = inline.TypeCondition?.Name.Value ?? activeTypeCondition;
                var nested = ResolveWrappingField(inline.SelectionSet, segment, nestedTypeCondition);

                if (nested is not null)
                {
                    return nested;
                }
            }
        }

        return null;
    }

    private static string FormatPath(ImmutableArray<FieldPathSegment> path)
    {
        if (path.IsEmpty)
        {
            return "$";
        }

        var builder = new System.Text.StringBuilder("$");
        for (var i = 0; i < path.Length; i++)
        {
            builder.Append('.');
            builder.Append(path[i].ResponseName);
        }

        return builder.ToString();
    }

    private static SelectionPath DeterminePath(DeliveryGroupSetKey key)
    {
        // The incremental plan roots at the longest shared ancestor of all usages in
        // its set. For siblings (same parent), every usage has the same
        // anchor path; for the general case we pick the deepest path because
        // after parent pruning no two usages in the same set sit on the same
        // parent chain.
        SelectionPath? best = null;

        foreach (var usage in key.Items)
        {
            if (usage.Path is null)
            {
                continue;
            }

            if (best is null || usage.Path.Length > best.Length)
            {
                best = usage.Path;
            }
        }

        return best ?? SelectionPath.Root;
    }

    private static IncrementalPlanDescriptor? ResolveParentDescriptor(
        DeliveryGroupSetKey key,
        Dictionary<DeliveryGroupSetKey, IncrementalPlanDescriptor> descriptorByKey)
    {
        // An incremental plan's "parent" is the plan whose key contains the parent
        // DeliveryGroup of any usage in this set. We pick the first usage's
        // parent chain; all other usages in the set share an equivalent
        // ancestry after parent pruning.
        foreach (var usage in key.Items)
        {
            var parent = usage.Parent;
            while (parent is not null)
            {
                foreach (var (candidateKey, candidate) in descriptorByKey)
                {
                    foreach (var candidateUsage in candidateKey.Items)
                    {
                        if (ReferenceEquals(candidateUsage, parent))
                        {
                            return candidate;
                        }
                    }
                }
                parent = parent.Parent;
            }
        }

        return null;
    }

    private static InlineFragmentNode StripDeferDirective(InlineFragmentNode node)
        => node.WithDirectives(RemoveDeferDirective(node.Directives));

    private static List<DirectiveNode> RemoveDeferDirective(IReadOnlyList<DirectiveNode> directives)
    {
        var remaining = new List<DirectiveNode>(directives.Count);

        for (var i = 0; i < directives.Count; i++)
        {
            if (!directives[i].Name.Value.Equals(
                DirectiveNames.Defer.Name,
                StringComparison.Ordinal))
            {
                remaining.Add(directives[i]);
            }
        }

        return remaining;
    }

    private static bool HasDeferDirective(InlineFragmentNode node)
    {
        for (var i = 0; i < node.Directives.Count; i++)
        {
            if (node.Directives[i].Name.Value.Equals(
                DirectiveNames.Defer.Name,
                StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private sealed class IncrementalPlanBucket(DeliveryGroupSetKey key)
    {
        public DeliveryGroupSetKey Key { get; } = key;
        public List<FieldOccurrence> Occurrences { get; } = [];

        public void Add(FieldOccurrence occurrence) => Occurrences.Add(occurrence);
    }

    private sealed class PathNode
    {
        public List<(string ResponseName, FieldNode FieldNode, NamedTypeNode? TypeCondition)> Contributions { get; } = [];
        public Dictionary<FieldPathSegment, PathNode> Children { get; } = [];

        public PathNode GetOrAddChild(FieldPathSegment segment)
        {
            if (!Children.TryGetValue(segment, out var child))
            {
                child = new PathNode();
                Children[segment] = child;
            }

            return child;
        }

        public void AddContribution(string responseName, FieldNode fieldNode, NamedTypeNode? typeCondition)
        {
            Contributions.Add((responseName, fieldNode, typeCondition));
        }
    }
}
