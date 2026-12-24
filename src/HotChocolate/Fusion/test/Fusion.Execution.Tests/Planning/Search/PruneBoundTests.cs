using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning.Search;

[Collection(SerialPlannerSearchCollection.Name)]
public sealed class PruneBoundTests(ITestOutputHelper output) : FusionTestBase
{
    [Theory]
    [InlineData("{ x y z }", 2)]
    [InlineData("{ a b c x y z }", 3)]
    public void Backlog_Should_CountRequiredOperations_When_LookupFieldsSpanSchemas(
        string selection,
        int expectedOperations)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query { a: Int x: Int @shareable y: Int @shareable }
            """,
            """
            # name: b
            type Query { b: Int y: Int @shareable z: Int @shareable }
            """,
            """
            # name: c
            type Query { c: Int x: Int @shareable z: Int @shareable }
            """);
        var set = Utf8GraphQLParser.Parse(selection).GetOperation(operationName: null).SelectionSet;
        var item = new OperationWorkItem(
            OperationWorkItemKind.Lookup,
            new SelectionSet(1, set, schema.QueryType, SelectionPath.Root));
        var empty = Backlog.Create(new LookupOperationBoundCache(schema));

        // act
        var pending = empty.Push(item);
        var popped = pending.Pop(out _);

        // assert
        Assert.Equal(expectedOperations, pending.Cost.MinimumOperationCount);
        Assert.Equal(10.0, pending.Cost.MinimumCost);
        Assert.Equal(empty.Cost, popped.Cost);
    }

    [Fact]
    public void Fuzz_Should_MatchReferencePlanMeasures_When_ExactBoundPrunes()
    {
        // arrange
        var seeds = PlannerSearchTests.GetBaselineSeeds(expansionLimit: 2_000).ToArray();
        var referenceOptions = new OperationPlannerOptions
        {
            PruneOnPathCostOnly = true,
            MaxExpandedNodes = 200_000
        };
        var exactOptions = new OperationPlannerOptions
        {
            UseExactPruneBound = true,
            MaxExpandedNodes = 2_000_000
        };
        var compared = 0;
        var referenceCaps = new List<int>();

        foreach (var seed in seeds)
        {
            // arrange
            var (schemas, operation) = PlannerFuzzGenerator.Generate(seed);
            var schema = ComposeSchema(schemas);

            // act
            OperationPlan reference;
            try
            {
                reference = PlanOperation(schema, operation, referenceOptions);
            }
            catch (OperationPlannerGuardrailException exception)
                when (exception.Reason is OperationPlannerGuardrailReason.MaxExpandedNodesExceeded)
            {
                output.WriteLine($"Seed {seed}: not comparable (reference expansion limit {exception.Limit}).");
                referenceCaps.Add(seed);
                continue;
            }

            OperationPlan exact;
            try
            {
                exact = PlanOperation(schema, operation, exactOptions);
            }
            catch (OperationPlannerGuardrailException exception)
            {
                output.WriteLine($"Seed {seed}: exact-bound planning failed ({exception.Message}).");
                throw;
            }

            // assert
            var referenceMeasures = PlanMeasures.Measure(reference);
            var exactMeasures = PlanMeasures.Measure(exact);
            if (referenceMeasures != exactMeasures)
            {
                var formatter = new YamlOperationPlanFormatter();
                Assert.Fail(
                    $"""
                    Seed {seed}: plan measures differ.
                    Path-cost-only: {referenceMeasures}
                    {formatter.Format(reference)}
                    Exact bound: {exactMeasures}
                    {formatter.Format(exact)}
                    """);
            }

            compared++;
        }

        // assert
        var summary = $"Compared {compared}/{seeds.Length} seeds against path-cost-only search "
            + $"with limit {referenceOptions.MaxExpandedNodes}; {seeds.Length - compared} not comparable.";
        output.WriteLine(summary);
        Assert.True(seeds.Length > 0 && compared * 5 >= seeds.Length * 4, summary);
        Assert.Equal((726, 728), (compared, seeds.Length));
        Assert.Equal<int>([812, 975], referenceCaps);
    }
}
