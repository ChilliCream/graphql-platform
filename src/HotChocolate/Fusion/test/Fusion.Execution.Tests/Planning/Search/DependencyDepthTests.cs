using System.Collections.Frozen;
using System.Collections.Immutable;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning.Search;

public sealed class DependencyDepthTests : FusionTestBase
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Plan_Should_KeepIndependentLookupsParallel_When_DepthScoringDiffers(bool useDependencyDepth)
    {
        // arrange
        var shape = PlannerShapes.Independent(4);
        var schema = ComposeSchema(shape.Schemas);
        var options = new OperationPlannerOptions { UseDependencyDepth = useDependencyDepth };

        // act
        var plan = PlanOperation(schema, shape.Operation, options);

        // assert
        Assert.Equal(new PlanMeasures(5, 2, 0), PlanMeasures.Measure(plan));
        DescribeGraph(plan).MatchInlineSnapshots(
            [
                "a []: userById { name id }",
                "s0 [a]: lookup_s0 { field0 }",
                "s1 [a]: lookup_s1 { field1 }",
                "s2 [a]: lookup_s2 { field2 }",
                "s3 [a]: lookup_s3 { field3 }"
            ]);
    }

    [Fact]
    public void Plan_Should_PlaceLookupOneLevelDeeper_When_KeyComesFromAnotherLookup()
    {
        // arrange
        var shape = PlannerShapes.WithAlternateKey(4);
        var schema = ComposeSchema(shape.Schemas);
        var options = new OperationPlannerOptions { UseDependencyDepth = true };

        // act
        var plan = PlanOperation(schema, shape.Operation, options);

        // assert
        Assert.Equal(new PlanMeasures(6, 3, 0), PlanMeasures.Measure(plan));
        DescribeGraph(plan).MatchInlineSnapshots(
            [
                "a []: userById { name id }",
                "s0 [a]: lookup_s0 { field0 email }",
                "s1 [a]: lookup_s1 { field1 }",
                "s2 [a]: lookup_s2 { field2 }",
                "s3 [a]: lookup_s3 { field3 }",
                "se [s0]: userByEmail { fieldE }"
            ]);
    }

    [Theory]
    [InlineData(NodeResolution.Gateway)]
    [InlineData(NodeResolution.SourceSchema)]
    public void Plan_Should_PreserveNodeBranchAndChild_When_DispatchModeDiffers(NodeResolution resolution)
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
        var options = new OperationPlannerOptions { UseDependencyDepth = true };

        // act
        var plan = PlanOperation(schema, """{ node(id: "p1") { ... on Product { price name } } }""", options);

        // assert
        var dispatch = Assert.IsType<NodeFieldExecutionNode>(plan.AllNodes.Single(node => node.Type == ExecutionNodeType.Node));
        Assert.Same(plan.AllNodes.Single(node => node.SchemaName == "a"), dispatch.Branches["Product"]);
        Assert.Equal(new PlanMeasures(3, resolution == NodeResolution.Gateway ? 2 : 3, 0), PlanMeasures.Measure(plan));
        DescribeGraph(plan).MatchInlineSnapshots(
            [
                "a [" + (resolution == NodeResolution.Gateway ? "dispatch" : "dispatch, fallback")
                    + "]: node { __typename ... on Product { __typename price id } }",
                "b [a]: productById { name }",
                "dispatch []",
                "fallback [dispatch]: node { __typename }"
            ]);
    }

    [Theory]
    [InlineData(15, true, true)]
    [InlineData(1, true, false)]
    [InlineData(15, false, false)]
    public void Plan_Should_ChooseBetweenParallelAndCoveringLookups_When_DepthPricingDiffers(
        double depthWeight,
        bool useDependencyDepth,
        bool expectParallel)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: root
            type Query { item: Item }
            type Item { id: ID! @shareable }
            """,
            """
            # name: provider
            type Query { providerById(id: ID! @is(field: "id")): Item @lookup @internal }
            type Item { id: ID! code: String! @shareable }
            """,
            """
            # name: third
            type Query { thirdById(id: ID! @is(field: "id")): Item @lookup @internal }
            type Item { id: ID! a: String @shareable }
            """,
            """
            # name: first
            type Query { firstById(id: ID! @is(field: "id")): Item @lookup @internal }
            type Item { id: ID! b: String @shareable }
            """,
            """
            # name: second
            type Query { secondById(id: ID! @is(field: "id")): Item @lookup @internal }
            type Item { id: ID! c: String @shareable }
            """,
            """
            # name: covering
            type Query { itemByCode(code: String! @is(field: "code")): Item @lookup @internal }
            type Item { code: String! @external a: String @shareable b: String @shareable c: String @shareable }
            """);
        var options = new OperationPlannerOptions
        {
            DepthWeight = depthWeight,
            UseDependencyDepth = useDependencyDepth
        };

        // act
        var plan = PlanOperation(schema, "{ item { a b c } }", options);

        // assert
        // Serial scoring (15, false) is the negative control: it selects the covering route.
        Assert.Equal(expectParallel ? new PlanMeasures(4, 2, 0) : new PlanMeasures(3, 3, 0), PlanMeasures.Measure(plan));
        DescribeGraph(plan).MatchInlineSnapshots(expectParallel
            ? [
                "first [root]: firstById { b }",
                "root []: item { id }",
                "second [root]: secondById { c }",
                "third [root]: thirdById { a }"
            ]
            : [
                "covering [provider]: itemByCode { a b c }",
                "provider [root]: providerById { code }",
                "root []: item { id }"
            ]);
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
            Options = new OperationPlannerOptions { UseDependencyDepth = true },
            SelectionSetIndex = index,
            Backlog = Backlog.Empty.Push(workItem),
            Steps =
            [
                new OperationPlanStep
                {
                    Id = 1,
                    Definition = ParseOperation(providerOperation),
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

    private static IEnumerable<string> DescribeGraph(OperationPlan plan)
        => plan.AllNodes.OrderBy(NodeName, StringComparer.Ordinal).Select(node =>
        {
            var providers = string.Join(", ", node.Dependencies.ToArray().Select(NodeName).Order(StringComparer.Ordinal));
            var label = $"{NodeName(node)} [{providers}]";
            if (node is OperationExecutionNode operation)
            {
                var definition = Utf8GraphQLParser.Parse(operation.Operation.Value.Span)
                    .Definitions.OfType<OperationDefinitionNode>().Single();
                var field = (FieldNode)definition.SelectionSet.Selections.Single();
                return $"{label}: {field.WithArguments([]).ToString(indented: false)}";
            }

            return label;
        });

    private static string NodeName(IOperationPlanNode node)
        => node is NodeFieldExecutionNode ? "dispatch" : ((ExecutionNode)node).SchemaName ?? "fallback";
}
