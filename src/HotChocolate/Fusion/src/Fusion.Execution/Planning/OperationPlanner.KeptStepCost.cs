using System.Collections.Immutable;
using HotChocolate.Fusion.Execution.Nodes;

namespace HotChocolate.Fusion.Planning;

public sealed partial class OperationPlanner
{
    private PlanSearchCost CostSurvivingOperationSteps(
        PlanNode node,
        bool allowEntityReuseSplitting,
        CancellationToken cancellationToken)
    {
        var operation = node.OperationDefinition;
        // Use the same empty/key-only removal and lookup merging as the execution tree.
        var steps = TransformPlanSteps(node.Steps, operation, marker: null);
        var graph = BuildExecutionGraph(
            steps,
            operation.Operation,
            operation.VariableDefinitions.Count > 0,
            allowEntityReuseSplitting,
            node.Steps.NextId(),
            cancellationToken);

        foreach (var executionNode in graph.ExecutionNodes.Values)
        {
            executionNode.Seal();
        }

        var depths = new Dictionary<IOperationPlanNode, int>(ReferenceEqualityComparer.Instance);
        var operationDepths = ImmutableDictionary.CreateBuilder<int, int>();
        var operationsPerLevel = new Dictionary<int, int>();
        var maxDepth = 0;
        foreach (var executionNode in graph.ExecutionNodes.Values)
        {
            switch (executionNode)
            {
                case OperationBatchExecutionNode batch:
                    foreach (var operationMember in batch.Operations)
                    {
                        Count(operationMember);
                    }
                    break;

                case ApolloOperationBatchExecutionNode batch:
                    foreach (var operationMember in batch.Operations)
                    {
                        Count(operationMember);
                    }
                    break;

                case OperationExecutionNode or ApolloOperationExecutionNode or EventStreamExecutionNode:
                    Count(executionNode);
                    break;
            }
        }

        var excessFanout = 0;
        foreach (var count in operationsPerLevel.Values)
        {
            excessFanout += Math.Max(0, count - _options.FanoutPenaltyThreshold);
        }

        return new PlanSearchCost(
            (maxDepth * _options.DepthWeight)
            + (operationDepths.Count * _options.OperationWeight)
            + (excessFanout * _options.ExcessFanoutWeight),
            operationDepths.ToImmutable());

        void Count(IOperationPlanNode operationNode)
        {
            var depth = GetDepth(operationNode);
            operationDepths.Add(operationNode.Id, depth);
            operationsPerLevel[depth] = operationsPerLevel.GetValueOrDefault(depth) + 1;
            maxDepth = Math.Max(maxDepth, depth);
        }

        int GetDepth(IOperationPlanNode planNode)
        {
            if (depths.TryGetValue(planNode, out var depth))
            {
                return depth;
            }

            switch (planNode)
            {
                case OperationBatchExecutionNode batch:
                    depth = GetMaxDepth(batch.Operations);
                    break;
                case ApolloOperationBatchExecutionNode batch:
                    depth = GetMaxDepth(batch.Operations);
                    break;
                default:
                    depth = GetMaxDepth(planNode.Dependencies);
                    if (planNode is OperationDefinition or OperationExecutionNode
                        or ApolloOperationExecutionNode or EventStreamExecutionNode)
                    {
                        depth++;
                    }
                    break;
            }

            depths.Add(planNode, depth);
            return depth;
        }

        int GetMaxDepth<T>(ReadOnlySpan<T> dependencies) where T : IOperationPlanNode
        {
            var depth = 0;
            foreach (var dependency in dependencies)
            {
                depth = Math.Max(depth, GetDepth(dependency));
            }
            return depth;
        }
    }
}
