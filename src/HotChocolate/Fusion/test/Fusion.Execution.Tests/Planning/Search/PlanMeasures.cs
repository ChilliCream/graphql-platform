using HotChocolate.Fusion.Execution.Nodes;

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

        foreach (var node in plan.AllNodes)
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

        return new PlanMeasures(operations, depth, repeatedLookups);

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

            var nodeDepth = node switch
            {
                OperationBatchExecutionNode batch => GetMemberDepth(batch.Operations),
                ApolloOperationBatchExecutionNode batch => GetMemberDepth(batch.Operations),
                _ => GetDependencyDepth(node.Dependencies) + (node is OperationDefinition
                    or OperationExecutionNode or ApolloOperationExecutionNode or EventStreamExecutionNode ? 1 : 0)
            };

            depths.Add(node, nodeDepth);
            return nodeDepth;
        }

        int GetMemberDepth(ReadOnlySpan<OperationDefinition> members)
        {
            // A transport group contributes its deepest member, not an additional operation.
            var memberDepth = 0;
            foreach (var member in members)
            {
                memberDepth = Math.Max(memberDepth, GetDepth(member));
            }

            return memberDepth;
        }

        int GetDependencyDepth(ReadOnlySpan<IOperationPlanNode> dependencies)
        {
            var dependencyDepth = 0;
            foreach (var dependency in dependencies)
            {
                dependencyDepth = Math.Max(dependencyDepth, GetDepth(dependency));
            }

            return dependencyDepth;
        }
    }
}
