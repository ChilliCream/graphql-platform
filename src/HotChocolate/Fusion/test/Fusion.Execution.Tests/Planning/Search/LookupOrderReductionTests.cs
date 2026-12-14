using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;

namespace HotChocolate.Fusion.Planning.Search;

[Collection(SerialPlannerSearchCollection.Name)]
public sealed class LookupOrderReductionTests(ITestOutputHelper output) : FusionTestBase
{
    [Fact]
    public void Fuzz_Should_ReachSameCost_When_OrderIsReduced()
    {
        // arrange
        var full = Environment.GetEnvironmentVariable("PLANNER_FUZZ_FULL") == "1";
        var seeds = PlannerSearchTests.GetBaselineSeeds(full ? int.MaxValue : 5_000).ToArray();
        var results = new (bool ReferenceCapped, string? Mismatch)[seeds.Length];
        var workerCount = Math.Min(2, Environment.ProcessorCount);
        var lastAssignedIndex = -1;

        // act
        Parallel.For(0, workerCount, new ParallelOptions { MaxDegreeOfParallelism = workerCount }, _ =>
        {
            var referenceOptions = CreateOptions(reduceOrder: false);
            var reducedOptions = CreateOptions(reduceOrder: true);
            while (true)
            {
                var index = Interlocked.Increment(ref lastAssignedIndex);
                if (index >= seeds.Length)
                {
                    break;
                }

                results[index] = CompareSeed(seeds[index], referenceOptions, reducedOptions);
            }
        });

        // assert
        var referenceCapped = new List<int>();
        var compared = 0;
        for (var index = 0; index < seeds.Length; index++)
        {
            var (capped, mismatch) = results[index];
            if (capped)
            {
                referenceCapped.Add(seeds[index]);
                continue;
            }

            if (mismatch is not null)
            {
                Assert.Fail(mismatch);
            }

            compared++;
        }

        var summary = $"Compared {compared}/{seeds.Length} selected seeds. Reference capped at "
            + $"{CreateOptions(reduceOrder: false).MaxExpandedNodes}: [{string.Join(", ", referenceCapped)}].";
        output.WriteLine(summary);
        Assert.True(seeds.Length > 0 && compared * 5 >= seeds.Length * 4, summary);

        static (bool ReferenceCapped, string? Mismatch) CompareSeed(
            int seed,
            OperationPlannerOptions referenceOptions,
            OperationPlannerOptions reducedOptions)
        {
            var (schemas, operation) = PlannerFuzzGenerator.Generate(seed);
            var schema = ComposeSchema(schemas);
            OperationPlan referencePlan;
            OperationPlanner.PlanSearchCost referenceCost;
            try
            {
                (referencePlan, referenceCost) = DependencyDepthTests.PlanWithCost(schema, operation, referenceOptions);
            }
            catch (OperationPlannerGuardrailException exception)
                when (exception.Reason is OperationPlannerGuardrailReason.MaxExpandedNodesExceeded)
            {
                return (true, null);
            }

            var (reducedPlan, reducedCost) = DependencyDepthTests.PlanWithCost(schema, operation, reducedOptions);
            if (!referenceCost.PathCost.Equals(reducedCost.PathCost))
            {
                var formatter = new YamlOperationPlanFormatter();
                return (false, $"Seed {seed}: reference cost {referenceCost.PathCost:R}, reduced cost {reducedCost.PathCost:R}.\n"
                    + $"Reference plan:\n{formatter.Format(referencePlan)}\nReduced plan:\n{formatter.Format(reducedPlan)}");
            }

            return (false, null);
        }
    }

    [Theory]
    [InlineData(10)]
    [InlineData(20)]
    public void Plan_Should_ExpandAtMostTwoNPlusTwoNodes_When_SchemasAreIndependent(int count)
    {
        // arrange
        (string Name, Func<int, (string[] Schemas, string Operation)> Build)[] shapes =
        [
            ("Independent", PlannerShapes.Independent),
            ("Nested", PlannerShapes.Nested),
            ("With requirement", PlannerShapes.WithRequirement),
            ("With alternate key", PlannerShapes.WithAlternateKey),
            ("With shared field", PlannerShapes.WithSharedField)
        ];
        var options = CreateOptions(reduceOrder: true);
        var limit = 2 * count + 2;

        // act
        var expansions = shapes.Select(shape =>
        {
            var (schemas, operation) = shape.Build(count);
            var plan = PlanOperation(ComposeSchema(schemas), operation, options);
            output.WriteLine($"{shape.Name}, N = {count}: {plan.ExpandedNodes} expanded nodes (limit {limit}).");
            return (shape.Name, plan.ExpandedNodes);
        }).ToArray();

        // assert
        Assert.All(expansions, result => Assert.True(result.ExpandedNodes <= limit,
            $"{result.Name}, N = {count} expanded {result.ExpandedNodes} nodes, more than {limit}."));
    }

    [Fact]
    public void Plan_Should_FallBack_When_KeyComesFromLaterStep()
    {
        // arrange
        // The ID lookup into B cannot echo email, even though topology lists B as a key source for C.
        var schema = CreateCompositeSchema(
            """
            enum fusion__Schema {
              A @fusion__schema_metadata(name: "a")
              B @fusion__schema_metadata(name: "b", kind: "ApolloFederation")
              C @fusion__schema_metadata(name: "c")
              D @fusion__schema_metadata(name: "d")
            }

            type Query @fusion__type(schema: A) {
              user: User @fusion__field(schema: A)
            }

            type User
              @fusion__type(schema: A)
              @fusion__type(schema: B)
              @fusion__type(schema: C)
              @fusion__type(schema: D)
              @fusion__lookup(schema: B, key: "id", field: "bById(id: ID!): User", map: ["id"], internal: true)
              @fusion__lookup(schema: C, key: "email", field: "cByEmail(email: String!): User", map: ["email"], internal: true)
              @fusion__lookup(schema: D, key: "id", field: "dById(id: ID!): User", map: ["id"], internal: true) {
              id: ID! @fusion__field(schema: A) @fusion__field(schema: B) @fusion__field(schema: D)
              email: String! @fusion__field(schema: B, sourceExternal: true) @fusion__field(schema: D)
              b: String @fusion__field(schema: B)
              c: String @fusion__field(schema: C)
              d: String @fusion__field(schema: D)
            }
            """);
        const string operation = "{ user { b c d } }";
        var (_, reference) = DependencyDepthTests.PlanWithCost(schema, operation, CreateOptions(reduceOrder: false));

        // act
        var (_, reduced) = DependencyDepthTests.PlanWithCost(schema, operation, CreateOptions(reduceOrder: true));

        // assert
        Assert.Equal(reference.PathCost, reduced.PathCost);
    }

    [Fact]
    public void Plan_Should_KeepLookupAlternatives_When_AnAddedProviderChangesTheDirectLookup()
    {
        // arrange
        var schema = CreateCompositeSchema(
            """
            enum fusion__Schema {
              A @fusion__schema_metadata(name: "a")
              C @fusion__schema_metadata(name: "c")
              Z @fusion__schema_metadata(name: "z")
            }

            type Query @fusion__type(schema: Z) {
              user: User @fusion__field(schema: Z)
            }

            type User
              @fusion__type(schema: A)
              @fusion__type(schema: C)
              @fusion__type(schema: Z)
              @fusion__lookup(schema: A, key: "id", field: "aById(id: ID!): User", map: ["id"], internal: true)
              @fusion__lookup(schema: C, key: "sku", field: "cBySku(sku: String!): User", map: ["sku"], internal: true)
              @fusion__lookup(schema: C, key: "email", field: "cByEmail(email: String!): User", map: ["email"], internal: true) {
              id: ID! @fusion__field(schema: A) @fusion__field(schema: Z)
              sku: String! @fusion__field(schema: Z)
              email: String! @fusion__field(schema: A)
              a: String @fusion__field(schema: A)
              c: String @fusion__field(schema: C)
            }
            """);
        const string operation = "{ user { a c } }";

        // act
        var (_, reference) = DependencyDepthTests.PlanWithCost(schema, operation, CreateOptions(reduceOrder: false));
        var (_, reduced) = DependencyDepthTests.PlanWithCost(schema, operation, CreateOptions(reduceOrder: true));

        // assert
        Assert.Equal(34.5, reference.PathCost);
        Assert.Equal(reference.PathCost, reduced.PathCost);
    }

    private static OperationPlannerOptions CreateOptions(bool reduceOrder)
        => new()
        {
            UseDependencyDepth = true,
            UseExactPruneBound = true,
            ReduceLookupOrder = reduceOrder,
            MaxExpandedNodes = 2_000_000
        };
}
