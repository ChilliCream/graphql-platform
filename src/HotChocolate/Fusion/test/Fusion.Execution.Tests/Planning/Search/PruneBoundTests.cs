using HotChocolate.Execution;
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
    public void Fuzz_Should_ReachReferenceCost_When_ExactBoundPrunes()
    {
        // arrange
        var seeds = PlannerSearchTests.GetBaselineSeeds(expansionLimit: 2_000).ToArray();
        var referenceOptions = new OperationPlannerOptions
        {
            ReduceLookupOrder = false,
            DeduplicateStates = false,
            DisableKeptStepCoverBound = true,
            MaxExpandedNodes = 200_000
        };
        var exactOptions = new OperationPlannerOptions
        {
            ReduceLookupOrder = false,
            DeduplicateStates = false,
            MaxExpandedNodes = 2_000_000
        };
        var compared = 0;

        // act
        foreach (var seed in seeds)
        {
            var (schemas, operation) = PlannerFuzzGenerator.Generate(seed);
            var schema = ComposeSchema(schemas);
            OperationPlanner.PlanSearchCost reference;
            try
            {
                (_, reference) = DependencyDepthTests.PlanWithCost(schema, operation, referenceOptions);
            }
            catch (OperationPlannerGuardrailException exception)
                when (exception.Reason is OperationPlannerGuardrailReason.MaxExpandedNodesExceeded)
            {
                output.WriteLine($"Seed {seed}: not comparable (reference expansion limit {exception.Limit}).");
                continue;
            }

            var (_, exact) = DependencyDepthTests.PlanWithCost(schema, operation, exactOptions);
            Assert.True(exact.PathCost.Equals(reference.PathCost),
                $"Seed {seed}: cover bound {exact.PathCost:R}, conservative bound {reference.PathCost:R}.");
            compared++;
        }

        // assert
        var summary = $"Compared {compared}/{seeds.Length} seeds against search without the cover bound "
            + $"with limit {referenceOptions.MaxExpandedNodes}; {seeds.Length - compared} not comparable.";
        output.WriteLine(summary);
        Assert.True(seeds.Length > 0 && compared * 5 >= seeds.Length * 4, summary);
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SerialPlannerSearchCollection
{
    public const string Name = "Serial planner search";
}
