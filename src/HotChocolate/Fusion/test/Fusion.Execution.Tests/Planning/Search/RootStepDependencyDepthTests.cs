using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.Fusion.Planning.Search;

public sealed class RootStepDependencyDepthTests : FusionTestBase
{
    [Fact]
    public void UseRootStep_Should_RaiseScoredDepth_When_ReusedStepSuppliesLookupKey()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query { user: User }
            type User { id: ID! }
            """,
            """
            # name: b
            type Query { userById(id: ID!): User @lookup @internal }
            type User { id: ID! @external name: String }
            """);
        var options = new OperationPlannerOptions { UseDependencyDepth = true, DepthWeight = 10 };
        var pool = new DefaultObjectPool<OrderedDictionary<string, List<FieldSelectionNode>>>(
            new DefaultPooledObjectPolicy<OrderedDictionary<string, List<FieldSelectionNode>>>());
        var planner = new OperationPlanner(
            schema,
            new OperationCompiler(schema, pool),
            options,
            TestPolicyResolver.Create());
        var root = Parse("{ user { id } }");
        var index = SelectionSetIndexer.Create(root);
        var rootId = index.GetId(root.SelectionSet);
        var userId = index.GetId(((FieldNode)root.SelectionSet.Selections[0]).SelectionSet!);
        var queue = new PlanQueue(schema);
        var workItem = OperationWorkItem.CreateRoot(new SelectionSet(
            rootId, root.SelectionSet, schema.QueryType, SelectionPath.Root)) with
        {
            Dependents = [2]
        };
        var current = new PlanNode
        {
            OperationDefinition = root,
            InternalOperationDefinition = root,
            ShortHash = "hash",
            SchemaName = "a",
            Options = options,
            SelectionSetIndex = index,
            Backlog = Backlog.Empty,
            Steps =
            [
                new OperationPlanStep
                {
                    Id = 1,
                    Definition = root,
                    Type = schema.QueryType,
                    RootSelectionSetId = rootId,
                    SelectionSets = [rootId, userId],
                    SchemaName = "a",
                    Target = SelectionPath.Root,
                    Source = SelectionPath.Root
                },
                new OperationPlanStep
                {
                    Id = 2,
                    Definition = Parse("""{ userById(id: "1") { name } }"""),
                    Type = schema.Types.GetType<FusionObjectTypeDefinition>("User"),
                    RootSelectionSetId = userId,
                    SelectionSets = [userId],
                    SchemaName = "b",
                    Target = SelectionPath.Root.AppendField("user"),
                    Source = SelectionPath.Root.AppendField("userById")
                }
            ],
            OperationStepCount = 2,
            MaxDepth = 1,
            OpsPerLevel = ImmutableDictionary<int, int>.Empty.Add(1, 2),
            OperationStepDepths = ImmutableDictionary<int, int>.Empty.Add(1, 1).Add(2, 1),
            ReservedRequirementIds = Array.Empty<uint>().ToFrozenSet()
        };

        // act
        UseRootStep(planner, current, 0, false, workItem, root.SelectionSet, index, Backlog.Empty, queue);

        // assert
        Assert.True(queue.TryDequeue(out var next, out var score));
        Assert.Equal(2, next.OperationStepDepths[2]);
        Assert.Equal(current.PathCost + options.DepthWeight, score);

        static OperationDefinitionNode Parse(string text)
            => Utf8GraphQLParser.Parse(text).Definitions.OfType<OperationDefinitionNode>().Single();
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UseRootStep")]
    private static extern void UseRootStep(
        OperationPlanner planner,
        PlanNode current,
        int rootStepIndex,
        bool mergeSelections,
        OperationWorkItem workItem,
        SelectionSetNode resolvable,
        ISelectionSetIndex index,
        Backlog backlog,
        PlanQueue possiblePlans);
}
