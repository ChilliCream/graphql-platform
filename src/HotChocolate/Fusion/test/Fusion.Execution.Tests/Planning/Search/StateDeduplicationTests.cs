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
    public void Fuzz_Should_PreservePlanMeasures_When_StatesAreDeduplicated()
    {
        // arrange
        var full = Environment.GetEnvironmentVariable("PLANNER_FUZZ_FULL") == "1";
        var seeds = PlannerSearchTests.GetBaselineSeeds(full ? 5_000 : 500).ToArray();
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
            try
            {
                reference = PlanOperation(schema, operation, referenceOptions);
            }
            catch (OperationPlannerGuardrailException exception)
                when (exception.Reason is OperationPlannerGuardrailReason.MaxExpandedNodesExceeded)
            {
                capped.Add(seed);
                continue;
            }

            var deduplicated = PlanOperation(schema, operation, deduplicatedOptions);
            AssertSamePlanMeasures(reference, deduplicated, $"Seed {seed}");

            compared++;
        }

        // assert
        var summary = $"Compared {compared}/{seeds.Length} seeds. Capped at {referenceOptions.MaxExpandedNodes}: "
            + $"[{string.Join(", ", capped)}].";
        output.WriteLine(summary);
        Assert.True(seeds.Length > 0 && compared * 5 >= seeds.Length * 4, summary);
        Assert.Equal(full ? 736 : 653, seeds.Length);
        Assert.Empty(capped);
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
    public void Plan_Should_ExpandFewerNodes_When_ShareableLookupHasASiblingRootField()
    {
        // arrange
        var (schemas, operation) = PlannerShapes.Shareable(12);
        schemas[0] = schemas[0].Replace("type Query {", "type Query { health: String", StringComparison.Ordinal);
        var schema = ComposeSchema(schemas);
        operation = "{ health " + operation[1..];

        // act
        var reference = PlanOperation(schema, operation, CreateOptions(deduplicate: false));
        var deduplicated = PlanOperation(schema, operation, CreateOptions(deduplicate: true));

        // assert
        output.WriteLine(
            $"Two root fields, N = 12: {reference.ExpandedNodes} to {deduplicated.ExpandedNodes} expansions.");
        AssertSamePlanMeasures(reference, deduplicated, "Two root fields, N = 12");
        Assert.True(deduplicated.ExpandedNodes < reference.ExpandedNodes);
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
            EventStreamDirective = new EventStreamDirective(
                ["users"], null, new SelectionSetNode([new FieldNode("id")]))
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
            Steps =
            [
                root with { Conditions = [new ExecutionNodeCondition { VariableName = "show", PassingValue = true }] }
            ]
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
        var aliased = node with
        {
            RequirementAliases = node.RequirementAliases.GetOrAdd(
                new FieldNode("id"),
                out _,
                isAvailable: _ => true,
                isPresent: null)
        };

        // act
        var (controlCount, aliasedCount) = EnqueueTwice(queue, node, aliased);

        // assert
        Assert.Equal(1, controlCount);
        Assert.Equal(2, aliasedCount);
    }

    private static void AssertSamePlanMeasures(OperationPlan reference, OperationPlan deduplicated, string scenario)
    {
        var referenceMeasures = PlanMeasures.Measure(reference);
        var deduplicatedMeasures = PlanMeasures.Measure(deduplicated);
        if (referenceMeasures != deduplicatedMeasures)
        {
            var formatter = new YamlOperationPlanFormatter();
            Assert.Fail($"{scenario}: reference {referenceMeasures}, deduplicated {deduplicatedMeasures}.\n"
                + $"Reference plan:\n{formatter.Format(reference)}\n"
                + $"Deduplicated plan:\n{formatter.Format(deduplicated)}");
        }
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

    private static (int ControlCount, int VariantCount) EnqueueTwice(
        PlanQueue queue,
        PlanNode control,
        PlanNode variant)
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
