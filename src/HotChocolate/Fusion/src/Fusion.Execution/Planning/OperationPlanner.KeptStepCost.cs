using System.Collections.Immutable;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Language;
using HotChocolate.Language.Visitors;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.Fusion.Planning;

public sealed partial class OperationPlanner
{
    private static readonly DefaultObjectPool<OrderedDictionary<string, List<FieldSelectionNode>>>
        s_previewFieldMaps = new(new FieldMapPooledObjectPolicy());

    private PlanSearchCost CostSurvivingOperationSteps(
        ImmutableList<PlanStep> planSteps,
        OperationDefinitionNode operation,
        OperationDefinitionNode internalOperation,
        PolicyPlanContext? policyContext,
        bool allowEntityReuseSplitting,
        bool isDeferredScope,
        CancellationToken cancellationToken)
    {
        var graph = BuildKeptStepGraph(
            planSteps, operation, internalOperation, policyContext, allowEntityReuseSplitting,
            isDeferredScope, cancellationToken);
        return CostKeptStepGraphs([new KeptStepScope(graph, ParentIndex: -1)]);
    }

    private PlanSearchCost CostRoutedScopes(
        PlanContextGraph contextGraph,
        PolicyPlanContext? policyContext,
        CancellationToken cancellationToken)
    {
        var root = contextGraph.RootInternalOperation;
        var incrementalScopes = contextGraph.RegisteredDeferContexts;
        var scopes = new List<KeptStepScope>
        {
            new(BuildKeptStepGraph(contextGraph.RootSteps, root, root, policyContext?.CreatePreview(),
                allowEntityReuseSplitting: !incrementalScopes.Any(), isDeferredScope: false,
                cancellationToken), ParentIndex: -1)
        };
        var indices = new Dictionary<IncrementalPlanDescriptor, int>();
        foreach (var scope in incrementalScopes)
        {
            indices.Add(scope.OwnerDescriptor!, scopes.Count);
            scopes.Add(new KeptStepScope(
                BuildKeptStepGraph(scope.ParentSteps, scope.ParentInternalOperation, scope.ParentInternalOperation,
                    policyContext?.CreatePreview(), allowEntityReuseSplitting: false, isDeferredScope: true,
                    cancellationToken),
                scope.OwnerDescriptor!.Parent is { } parent ? indices[parent] : 0));
        }

        return CostKeptStepGraphs(scopes);
    }

    private ExecutionPlanBuildContext BuildKeptStepGraph(
        ImmutableList<PlanStep> planSteps,
        OperationDefinitionNode operation,
        OperationDefinitionNode internalOperation,
        PolicyPlanContext? policyContext,
        bool allowEntityReuseSplitting,
        bool isDeferredScope,
        CancellationToken cancellationToken)
    {
        PolicyMarker? marker = null;
        if (policyContext is not null)
        {
            var compiler = new OperationCompiler(
                _schema, s_previewFieldMaps, _operationCompiler.MaxAllowedIncludeConditions,
                _operationCompiler.MaxAllowedDeferConditions)
            {
                MaxElementId = _operationCompiler.MaxElementId
            };
            var compiled = compiler.Compile(
                "preview", "preview", "preview",
                AddTypeNameToAbstractSelections(internalOperation, _schema.GetOperationType(internalOperation.Operation)));
            marker = PolicyMarker.TryCreate(_schema, policyContext, compiled);
        }

        var steps = TransformPlanSteps(planSteps, operation, marker);
        var graph = BuildExecutionGraph(
            steps,
            isDeferredScope ? OperationType.Query : operation.Operation,
            operation.VariableDefinitions.Count > 0 || marker is { HasVariables: true },
            allowEntityReuseSplitting,
            planSteps.NextId(),
            cancellationToken);

        foreach (var executionNode in graph.ExecutionNodes.Values)
        {
            executionNode.Seal();
        }

        return graph;
    }

    private PlanSearchCost CostKeptStepGraphs(IReadOnlyList<KeptStepScope> scopes)
    {
        var depths = new Dictionary<(int ScopeIndex, IOperationPlanNode Node), int>();
        var rootOperationDepths = ImmutableDictionary.CreateBuilder<int, int>();
        var operationsPerLevel = new Dictionary<int, int>();
        var operationCount = 0;
        var maxDepth = 0;
        for (var scopeIndex = 0; scopeIndex < scopes.Count; scopeIndex++)
        {
            foreach (var executionNode in scopes[scopeIndex].Graph.ExecutionNodes.Values)
            {
                switch (executionNode)
                {
                    case OperationBatchExecutionNode batch:
                        foreach (var member in batch.Operations)
                        {
                            Count(scopeIndex, member);
                        }
                        break;

                    case ApolloOperationBatchExecutionNode batch:
                        foreach (var member in batch.Operations)
                        {
                            Count(scopeIndex, member);
                        }
                        break;

                    case OperationExecutionNode or ApolloOperationExecutionNode or EventStreamExecutionNode:
                        Count(scopeIndex, executionNode);
                        break;
                }
            }
        }

        var excessFanout = 0;
        foreach (var count in operationsPerLevel.Values)
        {
            excessFanout += Math.Max(0, count - _options.FanoutPenaltyThreshold);
        }

        return new PlanSearchCost(
            (maxDepth * _options.DepthWeight)
            + (operationCount * _options.OperationWeight)
            + (excessFanout * _options.ExcessFanoutWeight),
            rootOperationDepths.ToImmutable());

        void Count(int scopeIndex, IOperationPlanNode operationNode)
        {
            var depth = GetDepth(scopeIndex, operationNode);
            if (scopeIndex == 0)
            {
                rootOperationDepths.Add(operationNode.Id, depth);
            }

            operationCount++;
            operationsPerLevel[depth] = operationsPerLevel.GetValueOrDefault(depth) + 1;
            maxDepth = Math.Max(maxDepth, depth);
        }

        int GetDepth(int scopeIndex, IOperationPlanNode planNode)
        {
            var key = (scopeIndex, planNode);
            if (depths.TryGetValue(key, out var depth))
            {
                return depth;
            }

            depth = planNode switch
            {
                OperationBatchExecutionNode batch => GetMaxDepth(scopeIndex, batch.Operations),
                ApolloOperationBatchExecutionNode batch => GetMaxDepth(scopeIndex, batch.Operations),
                _ => GetMaxDepth(scopeIndex, planNode.Dependencies)
            };

            var parentIndex = scopes[scopeIndex].ParentIndex;
            if (parentIndex >= 0)
            {
                ReadOnlySpan<int> parentDependencies = planNode switch
                {
                    OperationDefinition definition => definition.ParentDependencies,
                    ExecutionNode execution => execution.ParentDependencies,
                    _ => []
                };

                foreach (var id in parentDependencies)
                {
                    if (FindParentNode(scopes[parentIndex].Graph, id) is { } provider)
                    {
                        depth = Math.Max(depth, GetDepth(parentIndex, provider));
                    }
                }
            }

            if (planNode is OperationDefinition or OperationExecutionNode
                or ApolloOperationExecutionNode or EventStreamExecutionNode)
            {
                depth++;
            }

            depths.Add(key, depth);
            return depth;
        }

        int GetMaxDepth<T>(int scopeIndex, ReadOnlySpan<T> dependencies) where T : IOperationPlanNode
        {
            var depth = 0;
            foreach (var dependency in dependencies)
            {
                depth = Math.Max(depth, GetDepth(scopeIndex, dependency));
            }
            return depth;
        }
    }

    private static IOperationPlanNode? FindParentNode(ExecutionPlanBuildContext graph, int id)
    {
        if (graph.ExecutionNodes.TryGetValue(id, out var execution))
        {
            return execution;
        }

        foreach (var node in graph.ExecutionNodes.Values)
        {
            ReadOnlySpan<OperationDefinition> members = node switch
            {
                OperationBatchExecutionNode batch => batch.Operations,
                ApolloOperationBatchExecutionNode batch => batch.Operations,
                _ => []
            };
            foreach (var member in members)
            {
                if (member.Id == id)
                {
                    return member;
                }
            }
        }

        return graph.ExecutionNodes.GetValueOrDefault(ResolveRedirectedStepId(id, graph.RedirectedStepIds));
    }

    private readonly record struct KeptStepScope(ExecutionPlanBuildContext Graph, int ParentIndex);
}
