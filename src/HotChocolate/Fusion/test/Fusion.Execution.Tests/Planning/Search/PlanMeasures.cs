using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Rewriters;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning.Search;

internal readonly record struct PlanMeasures(int Operations, int Depth, int RepeatedLookups)
{
    public static PlanMeasures Measure(OperationPlan plan)
    {
        var operations = 0;
        var depth = 0;
        var repeatedLookups = 0;
        var lookups = new HashSet<(string? Schema, string Target)>();
        var depths = new Dictionary<IOperationPlanNode, int>(ReferenceEqualityComparer.Instance);

        var scopesByDeliveryGroup = plan.IncrementalPlans
            .SelectMany(scope => scope.DeliveryGroups.Select(group => (group, scope)))
            .ToDictionary(pair => pair.group, pair => (IOperationPlan)pair.scope);

        var providers = new Dictionary<IOperationPlan, List<Fetch>>();
        var prerequisites = new Dictionary<IOperationPlanNode, HashSet<IOperationPlanNode>>(ReferenceEqualityComparer.Instance);
        var scopes = new IOperationPlan[] { plan }.Concat(plan.IncrementalPlans).ToArray();
        foreach (var scope in scopes)
        {
            var fetches = new List<Fetch>();
            providers.Add(scope, fetches);
            foreach (var node in scope.AllNodes)
            {
                Register(node, scope);
                switch (node)
                {
                    case OperationExecutionNode operation:
                        AddFetch(operation, operation.Operation, operation.Source, [operation.Target], operation.Requirements);
                        break;
                    case ApolloOperationExecutionNode operation:
                        AddFetch(operation, operation.Operation, operation.Source, [operation.Target], operation.Requirements,
                            operation.Lookup.EntityTypeName);
                        break;
                    case OperationBatchExecutionNode batch:
                        AddMembers(batch, batch.Operations, []);
                        break;
                    case ApolloOperationBatchExecutionNode batch:
                        AddMembers(batch, batch.Operations, batch.Lookups);
                        break;
                }
            }

            void AddMembers(ExecutionNode group, ReadOnlySpan<OperationDefinition> members,
                ReadOnlySpan<ApolloEntityLookup> lookups)
            {
                for (var i = 0; i < members.Length; i++)
                {
                    var member = members[i];
                    Register(member, scope);
                    prerequisites[group].Add(member);
                    ReadOnlySpan<SelectionPath> targets = member switch
                    {
                        SingleOperationDefinition single => [single.Target],
                        BatchOperationDefinition batch => batch.Targets,
                        _ => []
                    };
                    if (lookups.IsEmpty)
                    {
                        AddFetch(member, member.SourceText, member.Source, targets, member.Requirements);
                    }
                    else
                    {
                        AddFetch(member, lookups[i].Operation, member.Source, targets, member.Requirements,
                            lookups[i].EntityTypeName);
                    }
                }
            }

            void AddFetch(IOperationPlanNode node, OperationSourceText text, SelectionPath source,
                ReadOnlySpan<SelectionPath> targets, ReadOnlySpan<OperationRequirement> requirements, string? entityType = null)
            {
                var selections = Utf8GraphQLParser.Parse(text.Value.Span, ParserOptions.Trusted)
                    .Definitions.OfType<OperationDefinitionNode>().Single().SelectionSet;
                var writes = new HashSet<SelectionPath>();
                foreach (var target in targets)
                {
                    foreach (var result in LocateSource(selections, source, 0))
                    {
                        CollectFields(result, target, null, writes, leavesOnly: false, entityType);
                    }
                }

                var reads = new HashSet<SelectionPath>();
                foreach (var requirement in requirements)
                {
                    CollectFields(ValueSelectionToSelectionSetRewriter.Rewrite([requirement.Map]),
                        requirement.Path, requirement.InternalAlias, reads, leavesOnly: true);
                    var contextMaps = ValueSelectionToSelectionSetRewriter.RewriteContextPaths([requirement.Map]);
                    foreach (var root in requirement.ContextRoots)
                    {
                        if (contextMaps.TryGetValue(root.Name, out var contextMap))
                        {
                            CollectFields(contextMap, root.Path, null, reads, leavesOnly: true);
                        }
                    }
                }

                fetches.Add(new Fetch(node, reads, writes));
            }
        }

        foreach (var scope in scopes)
        {
            foreach (var consumer in providers[scope])
            {
                foreach (var read in consumer.Reads)
                {
                    AddDataFlowEdges(scope, consumer, read);
                }
            }
        }

        MeasureScope(plan);
        foreach (var incremental in plan.IncrementalPlans)
        {
            MeasureScope(incremental);
        }

        return new PlanMeasures(operations, depth, repeatedLookups);

        void MeasureScope(IOperationPlan scope)
        {
            foreach (var node in scope.AllNodes)
            {
                switch (node)
                {
                    case OperationBatchExecutionNode batch:
                        CountMembers(batch.Operations);
                        break;

                    case ApolloOperationBatchExecutionNode batch:
                        CountMembers(batch.Operations);
                        break;

                    case OperationExecutionNode operation:
                        CountOperation(operation.SchemaName, operation.Target.ToString(), operation.LookupTypeName);
                        break;

                    case ApolloOperationExecutionNode operation:
                        CountOperation(operation.SchemaName, operation.Target.ToString(), operation.Lookup.EntityTypeName);
                        break;
                }

                depth = Math.Max(depth, GetDepth(node));
            }
        }

        void CountMembers(ReadOnlySpan<OperationDefinition> members)
        {
            foreach (var member in members)
            {
                var target = member switch
                {
                    SingleOperationDefinition single => single.Target.ToString(),
                    BatchOperationDefinition batch => string.Join(",", batch.Targets.ToArray().Select(t => t.ToString())),
                    _ => ""
                };
                CountOperation(member.SchemaName, target, member.LookupTypeName);
            }
        }

        void CountOperation(string? schema, string target, string? lookupType)
        {
            operations++;
            if (lookupType is not null && !lookups.Add((schema, target)))
            {
                repeatedLookups++;
            }
        }

        int GetDepth(IOperationPlanNode node)
        {
            if (depths.TryGetValue(node, out var cachedDepth))
            {
                return cachedDepth;
            }

            var nodeDepth = 0;
            foreach (var dependency in prerequisites[node])
            {
                nodeDepth = Math.Max(nodeDepth, GetDepth(dependency));
            }

            if (node is OperationDefinition or OperationExecutionNode or ApolloOperationExecutionNode
                or EventStreamExecutionNode)
            {
                nodeDepth++;
            }

            depths.Add(node, nodeDepth);
            return nodeDepth;
        }

        IOperationPlan? EnclosingScope(IOperationPlan scope)
        {
            if (scope is not IncrementalPlan incremental)
            {
                return null;
            }

            foreach (var group in incremental.DeliveryGroups)
            {
                for (var ancestor = group.Parent; ancestor is not null; ancestor = ancestor.Parent)
                {
                    if (scopesByDeliveryGroup.TryGetValue(ancestor, out var enclosing)
                        && !ReferenceEquals(enclosing, incremental))
                    {
                        return enclosing;
                    }
                }
            }

            return plan;
        }

        void Register(IOperationPlanNode node, IOperationPlan scope)
        {
            var dependencies = new HashSet<IOperationPlanNode>(node.Dependencies.ToArray(), ReferenceEqualityComparer.Instance);
            if (EnclosingScope(scope) is { } owner)
            {
                ReadOnlySpan<int> parentDependencies = node switch
                {
                    ExecutionNode execution => execution.ParentDependencies,
                    OperationDefinition definition => definition.ParentDependencies,
                    _ => []
                };
                foreach (var id in parentDependencies)
                {
                    dependencies.Add(owner.GetNodeById(id));
                }
            }

            prerequisites.Add(node, dependencies);
        }

        void AddDataFlowEdges(IOperationPlan scope, Fetch consumer, SelectionPath read)
        {
            var candidates = new List<Fetch>();
            for (var visible = scope; visible is not null; visible = EnclosingScope(visible))
            {
                foreach (var provider in providers[visible])
                {
                    if (!ReferenceEquals(provider.Node, consumer.Node)
                        && provider.Writes.Any(write => Covers(write, read)))
                    {
                        candidates.Add(provider);
                    }
                }
            }

            // A scheduled producer identifies the source even when another fetch projects a copy of the same field.
            if (candidates.Any(provider => Reaches(consumer.Node, provider.Node)))
            {
                return;
            }

            foreach (var provider in candidates)
            {
                // A fetch that needs the value itself can only echo it. It cannot supply a missing key.
                if (!provider.Reads.Any(input => Covers(input, read)) && !Reaches(provider.Node, consumer.Node))
                {
                    prerequisites[consumer.Node].Add(provider.Node);
                }
            }
        }

        bool Reaches(IOperationPlanNode from, IOperationPlanNode target)
        {
            var pending = new Stack<IOperationPlanNode>(prerequisites[from]);
            var seen = new HashSet<IOperationPlanNode>(ReferenceEqualityComparer.Instance);
            while (pending.TryPop(out var next))
            {
                if (ReferenceEquals(next, target))
                {
                    return true;
                }

                if (seen.Add(next))
                {
                    foreach (var dependency in prerequisites[next])
                    {
                        pending.Push(dependency);
                    }
                }
            }

            return false;
        }
    }

    private static IEnumerable<SelectionSetNode> LocateSource(SelectionSetNode set, SelectionPath source, int index)
    {
        if (index == source.Length)
        {
            yield return set;
            yield break;
        }

        var segment = source[index];
        foreach (var selection in set.Selections)
        {
            var next = selection switch
            {
                FieldNode { SelectionSet: { } child } field when segment.Kind == SelectionPathSegmentKind.Field
                    && (field.Alias ?? field.Name).Value == segment.Name => child,
                InlineFragmentNode fragment when segment.Kind == SelectionPathSegmentKind.InlineFragment
                    && fragment.TypeCondition?.Name.Value == segment.Name => fragment.SelectionSet,
                _ => null
            };
            if (next is not null)
            {
                foreach (var result in LocateSource(next, source, index + 1))
                {
                    yield return result;
                }
            }
        }
    }

    private static void CollectFields(SelectionSetNode set, SelectionPath path, string? alias,
        HashSet<SelectionPath> fields, bool leavesOnly, string? entityType = null)
    {
        foreach (var selection in set.Selections)
        {
            switch (selection)
            {
                case FieldNode field:
                    var fieldPath = path.AppendField(alias ?? (field.Alias ?? field.Name).Value);
                    if (!leavesOnly || field.SelectionSet is null)
                    {
                        fields.Add(fieldPath);
                    }

                    if (field.SelectionSet is { } child)
                    {
                        CollectFields(child, fieldPath, null, fields, leavesOnly);
                    }

                    break;
                case InlineFragmentNode fragment:
                    var narrowed = fragment.TypeCondition is { } type && type.Name.Value != entityType
                        ? path.AppendFragment(type.Name.Value)
                        : path;
                    CollectFields(fragment.SelectionSet, narrowed, alias, fields, leavesOnly);
                    break;
            }
        }
    }

    private static bool Covers(SelectionPath provider, SelectionPath read)
    {
        var index = 0;
        for (var i = 0; i < read.Length; i++)
        {
            if (index < provider.Length && provider[index] == read[i])
            {
                index++;
            }
            else if (read[i].Kind != SelectionPathSegmentKind.InlineFragment)
            {
                return false;
            }
        }

        return index == provider.Length;
    }

    private sealed record Fetch(IOperationPlanNode Node, HashSet<SelectionPath> Reads, HashSet<SelectionPath> Writes);
}
