using System.Collections.Frozen;
using System.Collections.Immutable;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Types.Directives;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning.Search;

[Collection(SerialPlannerSearchCollection.Name)]
public sealed class StateDeduplicationTests(ITestOutputHelper output) : FusionTestBase
{
    [Fact]
    public void Fuzz_Should_ReachSameCost_When_StatesAreDeduplicated()
    {
        // arrange
        var seeds = PlannerSearchTests.GetBaselineSeeds(int.MaxValue).ToArray();
        var referenceOptions = CreateOptions(deduplicate: false);
        var deduplicatedOptions = CreateOptions(deduplicate: true);
        var capped = new List<int>();
        var compared = 0;

        // act
        foreach (var seed in seeds)
        {
            var (schemas, operation) = PlannerFuzzGenerator.Generate(seed);
            var schema = ComposeSchema(schemas);
            OperationPlan reference;
            OperationPlanner.PlanSearchCost referenceCost;
            try
            {
                (reference, referenceCost) = DependencyDepthTests.PlanWithCost(schema, operation, referenceOptions);
            }
            catch (OperationPlannerGuardrailException exception)
                when (exception.Reason is OperationPlannerGuardrailReason.MaxExpandedNodesExceeded)
            {
                capped.Add(seed);
                continue;
            }

            var (deduplicated, deduplicatedCost) = DependencyDepthTests.PlanWithCost(
                schema, operation, deduplicatedOptions);
            if (!referenceCost.PathCost.Equals(deduplicatedCost.PathCost))
            {
                var formatter = new YamlOperationPlanFormatter();
                Assert.Fail($"Seed {seed}: reference cost {referenceCost.PathCost:R}, "
                    + $"deduplicated cost {deduplicatedCost.PathCost:R}.\n"
                    + $"Reference plan:\n{formatter.Format(reference)}\n"
                    + $"Deduplicated plan:\n{formatter.Format(deduplicated)}");
            }

            compared++;
        }

        // assert
        var summary = $"Compared {compared}/{seeds.Length} seeds. Capped at {referenceOptions.MaxExpandedNodes}: "
            + $"[{string.Join(", ", capped)}].";
        output.WriteLine(summary);
        Assert.True(seeds.Length > 0 && compared * 5 >= seeds.Length * 4, summary);
    }

    [Fact]
    public void Plan_Should_ExpandAtMostFifteenThousandNodes_When_TwelveFieldsAreShareable()
    {
        // arrange
        var (schemas, operation) = PlannerShapes.Shareable(12);
        var schema = ComposeSchema(schemas);

        // act
        var options = KeptStepCostTests.CreateOptions();
        var (plan, cost) = DependencyDepthTests.PlanWithCost(schema, operation, options);

        // assert
        output.WriteLine($"Shareable N = 12: {plan.ExpandedNodes} expanded nodes at cost {cost.PathCost:R}.");
        Assert.InRange(plan.ExpandedNodes, 1, 15_000);
    }

    [Fact]
    public void Plan_Should_ExpandFewerNodes_When_ShareableLookupHasASiblingRootField()
    {
        // arrange
        var (schemas, operation) = PlannerShapes.Shareable(12);
        schemas[0] = schemas[0].Replace("type Query {", "type Query { health: String", StringComparison.Ordinal);
        var schema = ComposeSchema(schemas);
        operation = "{ health " + operation[1..];

        // act
        var (reference, referenceCost) = DependencyDepthTests.PlanWithCost(
            schema, operation, CreateOptions(deduplicate: false));
        var (deduplicated, deduplicatedCost) = DependencyDepthTests.PlanWithCost(
            schema, operation, CreateOptions(deduplicate: true));

        var (kept, keptCost) = DependencyDepthTests.PlanWithCost(schema, operation, KeptStepCostTests.CreateOptions());

        // assert
        output.WriteLine($"Two root fields, N = 12: {reference.ExpandedNodes} to {deduplicated.ExpandedNodes} expansions.");
        output.WriteLine($"All five: {kept.ExpandedNodes} expansions at {keptCost.PathCost:R}.");
        Assert.Equal(referenceCost.PathCost, deduplicatedCost.PathCost);
        Assert.True(deduplicated.ExpandedNodes < reference.ExpandedNodes);
        Assert.InRange(kept.ExpandedNodes, 1, 15_000);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(1, 4)]
    public void Plan_Should_ReachSameKeptCost_When_ScalarSiblingsShareASource(int source, int expectedOperations)
    {
        // arrange
        var (schemas, operation) = PlannerShapes.Shareable(4);
        schemas[source] = schemas[source].Replace(
            "type Query {", "type Query { health: String status: String", StringComparison.Ordinal);
        var schema = ComposeSchema(schemas);
        operation = "{ health status " + operation[1..];
        var referenceOptions = KeptStepCostTests.CreateOptions();
        referenceOptions.DisableKeptStepCoverBound = true;

        // act
        var (_, referenceCost) = DependencyDepthTests.PlanWithCost(schema, operation, referenceOptions);
        var (plan, cost) = DependencyDepthTests.PlanWithCost(schema, operation, KeptStepCostTests.CreateOptions());

        // assert
        Assert.Equal(referenceCost.PathCost, cost.PathCost);
        Assert.Equal(expectedOperations, PlanMeasures.Measure(plan).Operations);
    }

    [Fact]
    public void Plan_Should_NotDeduplicate_When_NodeHasDeferAnchor()
    {
        // arrange
        var (queue, node) = CreateKeyableNode();
        var deferred = node with { DeferAnchorPath = SelectionPath.Root.AppendField("userById") };

        // act
        var (controlCount, deferredCount) = EnqueueTwice(queue, node, deferred);

        // assert
        Assert.Equal(1, controlCount);
        Assert.Equal(2, deferredCount);
    }

    [Fact]
    public void Plan_Should_NotDeduplicate_When_NodeHasEventStream()
    {
        // arrange
        var (queue, node) = CreateKeyableNode();
        var streaming = node with
        {
            EventStreamDirective = new EventStreamDirective(["users"], null, new SelectionSetNode([new FieldNode("id")]))
        };

        // act
        var (controlCount, streamingCount) = EnqueueTwice(queue, node, streaming);

        // assert
        Assert.Equal(1, controlCount);
        Assert.Equal(2, streamingCount);
    }

    [Fact]
    public void Plan_Should_NotDeduplicate_When_StepHasCondition()
    {
        // arrange
        var (queue, node) = CreateKeyableNode();
        var root = (OperationPlanStep)node.Steps[0];
        var conditional = node with
        {
            Steps = [root with { Conditions = [new ExecutionNodeCondition { VariableName = "show", PassingValue = true }] }]
        };

        // act
        var (controlCount, conditionalCount) = EnqueueTwice(queue, node, conditional);

        // assert
        Assert.Equal(1, controlCount);
        Assert.Equal(2, conditionalCount);
    }

    [Fact]
    public void Plan_Should_NotDeduplicate_When_NodeHasRequirementAliases()
    {
        // arrange
        var (queue, node) = CreateKeyableNode();
        var aliased = node with { RequirementAliases = node.RequirementAliases.GetOrAdd(new FieldNode("id"), out _) };

        // act
        var (controlCount, aliasedCount) = EnqueueTwice(queue, node, aliased);

        // assert
        Assert.Equal(1, controlCount);
        Assert.Equal(2, aliasedCount);
    }

    private static (PlanQueue Queue, PlanNode Node) CreateKeyableNode()
    {
        var (schemas, _) = PlannerShapes.Shareable(3);
        var schema = ComposeSchema(schemas);
        var operation = Utf8GraphQLParser.Parse("""{ userById(id: "1") { name id } }""")
            .Definitions.OfType<OperationDefinitionNode>().Single();
        var index = SelectionSetIndexer.Create(operation);
        var rootId = index.GetId(operation.SelectionSet);
        var entityId = index.GetId(((FieldNode)operation.SelectionSet.Selections[0]).SelectionSet!);
        var node = new PlanNode
        {
            OperationDefinition = operation,
            InternalOperationDefinition = operation,
            ShortHash = "hash",
            SchemaName = "a",
            Options = CreateOptions(deduplicate: true),
            SelectionSetIndex = index,
            Backlog = Backlog.Empty,
            Steps =
            [
                new OperationPlanStep
                {
                    Id = 1,
                    Definition = operation,
                    Type = schema.QueryType,
                    RootSelectionSetId = rootId,
                    SelectionSets = [rootId, entityId],
                    SchemaName = "a",
                    Target = SelectionPath.Root,
                    Source = SelectionPath.Root
                }
            ],
            OperationStepCount = 1,
            MaxDepth = 1,
            OperationStepDepths = ImmutableDictionary<int, int>.Empty.Add(1, 1),
            OpsPerLevel = ImmutableDictionary<int, int>.Empty.Add(1, 1),
            ReservedRequirementIds = Array.Empty<uint>().ToFrozenSet()
        };
        return (new PlanQueue(schema), node);
    }

    private static (int ControlCount, int VariantCount) EnqueueTwice(PlanQueue queue, PlanNode control, PlanNode variant)
    {
        queue.Enqueue(control);
        queue.Enqueue(control);
        var controlCount = queue.Count;
        queue.Clear();
        queue.Enqueue(variant);
        queue.Enqueue(variant);
        return (controlCount, queue.Count);
    }

    private static OperationPlannerOptions CreateOptions(bool deduplicate)
        => new()
        {
            UseDependencyDepth = true,
            UseExactPruneBound = true,
            ReduceLookupOrder = true,
            DeduplicateStates = deduplicate,
            MaxExpandedNodes = 2_000_000
        };
}
