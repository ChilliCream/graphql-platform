using System.Collections.Frozen;
using System.Collections.Immutable;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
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
        var plan = PlanOperation(schema, operation, CreateOptions(deduplicate: true));

        // assert
        output.WriteLine($"Shareable N = 12: {plan.ExpandedNodes} expanded nodes.");
        Assert.InRange(plan.ExpandedNodes, 1, 15_000);
    }

    [Fact]
    public void Plan_Should_NotDeduplicate_When_NodeHasDeferAnchor()
    {
        // arrange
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
        var deferred = node with { DeferAnchorPath = SelectionPath.Root.AppendField("userById") };
        var queue = new PlanQueue(schema);

        // act
        queue.Enqueue(node);
        queue.Enqueue(node);
        var withNoAnchor = queue.Count;
        queue.Clear();
        queue.Enqueue(deferred);
        queue.Enqueue(deferred);

        // assert
        Assert.Equal(1, withNoAnchor);
        Assert.Equal(2, queue.Count);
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
