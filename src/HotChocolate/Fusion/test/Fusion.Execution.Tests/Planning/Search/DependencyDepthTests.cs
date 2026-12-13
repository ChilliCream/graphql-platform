using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Rewriters;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.Fusion.Planning.Search;

public sealed class DependencyDepthTests : FusionTestBase
{
    [Fact]
    public void Plan_Should_CostThirtySevenPointFive_When_FourSchemasAddOneFieldEach()
    {
        // arrange
        var shape = PlannerShapes.Independent(4);
        var options = new OperationPlannerOptions();

        // act
        var (_, cost) = PlanWithCost(shape, options);

        // assert
        Assert.Equal(37.5, cost.PathCost);
        cost.StepDepths.Values.Order().Select(depth => depth.ToString(CultureInfo.InvariantCulture))
            .MatchInlineSnapshots(["1", "2", "2", "2", "2"]);
    }

    [Theory]
    [InlineData(8, 54)]
    [InlineData(3, 57)]
    public void Plan_Should_PlaceLookupOneLevelDeeper_When_KeyComesFromAnotherLookup(
        int fanoutThreshold,
        double expectedCost)
    {
        // arrange
        var shape = PlannerShapes.WithAlternateKey(4);
        var options = new OperationPlannerOptions
        {
            FanoutPenaltyThreshold = fanoutThreshold
        };

        // act
        var (plan, cost) = PlanWithCost(shape, options);

        // assert
        Assert.Equal(expectedCost, cost.PathCost);
        plan.AllNodes.OrderBy(node => node.SchemaName, StringComparer.Ordinal)
            .Select(node => $"{node.SchemaName}: {cost.StepDepths[node.Id]}")
            .MatchInlineSnapshots(["a: 1", "s0: 2", "s1: 2", "s2: 2", "s3: 2", "se: 3"]);
    }

    [Theory]
    [InlineData(NodeResolution.Gateway, 1, 2)]
    [InlineData(NodeResolution.SourceSchema, 2, 3)]
    public void Plan_Should_PriceNodeBranchAndChild_When_DispatchModeDiffers(
        NodeResolution resolution,
        int branchDepth,
        int childDepth)
    {
        // arrange
        var schema = ComposeSchema(
            options =>
            {
                options.Merger.EnableGlobalObjectIdentification = true;
                options.Merger.NodeResolution = resolution;
            },
            """
            # name: a
            type Query { node(id: ID!): Node @lookup @shareable }
            interface Node { id: ID! }
            type Product implements Node @key(fields: "id") { id: ID! price: Int }
            """,
            """
            # name: b
            type Query { productById(id: ID!): Product @lookup @internal }
            type Product @key(fields: "id") { id: ID! @external name: String }
            """);
        var options = new OperationPlannerOptions();

        // act
        var (plan, cost) = PlanWithCost(schema, """{ node(id: "p1") { ... on Product { price name } } }""", options);

        // assert
        var branch = plan.AllNodes.OfType<OperationExecutionNode>().Single(node => node.SchemaName == "a");
        var child = plan.AllNodes.OfType<OperationExecutionNode>().Single(node => node.SchemaName == "b");
        Assert.Equal(branchDepth, cost.StepDepths[branch.Id]);
        Assert.Equal(childDepth, cost.StepDepths[child.Id]);
    }

    [Theory]
    [InlineData("{ user { id name } }")]
    [InlineData("{ user { name } }")]
    public void EnqueueBranches_Should_PriceRequirementLookupFromKeyProvider_When_AnotherStepSpillsIt(
        string providerOperation)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query { user: User }
            type User @key(fields: "id") { id: ID! name: String }
            """,
            """
            # name: b
            type Query { userById(id: ID! @is(field: "id")): User @lookup @internal }
            type User @key(fields: "id") {
              id: ID! @external
              score: Int
              total(name: String @require(field: "name")): Int
            }
            """);
        var operation = ParseOperation("{ user { total } }");
        var index = SelectionSetIndexer.Create(operation);
        var user = schema.Types.GetType<FusionObjectTypeDefinition>("User");
        var userSelection = ((FieldNode)operation.SelectionSet.Selections[0]).SelectionSet!;
        var selectionSetId = index.GetId(userSelection);
        var provider = ParseOperation(providerOperation);
        var providerUserSelection = ((FieldNode)provider.SelectionSet.Selections[0]).SelectionSet!;
        var indexBuilder = index.ToBuilder();
        indexBuilder.Register(operation.SelectionSet, provider.SelectionSet);
        indexBuilder.Register(userSelection, providerUserSelection);
        index = indexBuilder.Build();
        var path = SelectionPath.Root.AppendField("user");
        var workItem = new FieldRequirementWorkItem(
            new FieldSelection(selectionSetId, (FieldNode)userSelection.Selections[0], user.Fields["total"], path),
            new StepConsumer(2))
        {
            ParentDepth = 2,
            KeyProviderStepId = 2
        };
        var node = new PlanNode
        {
            OperationDefinition = operation,
            InternalOperationDefinition = operation,
            ShortHash = "hash",
            SchemaName = "b",
            Options = new OperationPlannerOptions(),
            SelectionSetIndex = index,
            Backlog = Backlog.Empty.Push(workItem),
            Steps =
            [
                new OperationPlanStep
                {
                    Id = 1,
                    Definition = provider,
                    Type = schema.QueryType,
                    RootSelectionSetId = index.GetId(operation.SelectionSet),
                    SelectionSets = [selectionSetId],
                    SchemaName = "a",
                    Target = SelectionPath.Root,
                    Source = SelectionPath.Root,
                    Dependents = [2]
                },
                new OperationPlanStep
                {
                    Id = 2,
                    Definition = ParseOperation("""{ userById(id: "1") { score } }"""),
                    Type = user,
                    RootSelectionSetId = selectionSetId,
                    SelectionSets = [selectionSetId],
                    SchemaName = "b",
                    Target = path,
                    Source = SelectionPath.Root.AppendField("userById")
                }
            ],
            OperationStepCount = 2,
            MaxDepth = 2,
            OpsPerLevel = ImmutableDictionary<int, int>.Empty.Add(1, 1).Add(2, 1),
            OperationStepDepths = ImmutableDictionary<int, int>.Empty.Add(1, 1).Add(2, 2),
            ReservedRequirementIds = Array.Empty<uint>().ToFrozenSet()
        };
        var queue = new PlanQueue(schema);

        // act
        queue.EnqueueBranches(node);
        PlanNode? lookupBranch = null;
        while (queue.TryDequeue(out var branch, out _))
        {
            if (branch.Backlog.Peek() is FieldRequirementWorkItem { Lookup: not null })
            {
                lookupBranch = branch;
                break;
            }
        }

        // assert
        Assert.NotNull(lookupBranch);
        var pending = Assert.IsType<FieldRequirementWorkItem>(lookupBranch.Backlog.Peek());
        Assert.Equal(1, pending.KeyProviderStepId);
        Assert.Equal(2, lookupBranch.Backlog.Cost.MaxProjectedDepth);
        Assert.Equal(1, lookupBranch.Backlog.Cost.ProjectedOpsPerLevel[2]);

        static OperationDefinitionNode ParseOperation(string text)
            => Utf8GraphQLParser.Parse(text).Definitions.OfType<OperationDefinitionNode>().Single();
    }

    private static (OperationPlan Plan, OperationPlanner.PlanSearchCost Cost) PlanWithCost(
        (string[] Schemas, string Operation) shape,
        OperationPlannerOptions options)
        => PlanWithCost(ComposeSchema(shape.Schemas), shape.Operation, options);

    internal static (OperationPlan Plan, OperationPlanner.PlanSearchCost Cost) PlanWithCost(
        FusionSchemaDefinition schema,
        string operationText,
        OperationPlannerOptions options)
    {
        var rewriter = new DocumentRewriter(schema, removeStaticallyExcludedSelections: true);
        var document = rewriter.RewriteDocument(Utf8GraphQLParser.Parse(operationText), operationName: null);
        var operation = document.Definitions.OfType<OperationDefinitionNode>().Single();
        var pool = new DefaultObjectPool<OrderedDictionary<string, List<FieldSelectionNode>>>(
            new DefaultPooledObjectPolicy<OrderedDictionary<string, List<FieldSelectionNode>>>());
        var planner = new OperationPlanner(schema, new OperationCompiler(schema, pool), options, TestPolicyResolver.Create());
        var plan = planner.CreatePlan("operation", "hash", "hash", operation, out var cost, default);
        return (plan, cost);
    }
}
