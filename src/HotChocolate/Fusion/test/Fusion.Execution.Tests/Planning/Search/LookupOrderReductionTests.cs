using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning.Search;

[Collection(SerialPlannerSearchCollection.Name)]
public sealed class LookupOrderReductionTests(ITestOutputHelper output) : FusionTestBase
{
    [Fact]
    public void Fuzz_Should_PreservePlanMeasures_When_OrderIsReduced()
    {
        // arrange
        var full = Environment.GetEnvironmentVariable("PLANNER_FUZZ_FULL") == "1";
        var seeds = PlannerSearchTests.GetBaselineSeeds(5_000).Take(full ? int.MaxValue : 50).ToArray();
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
        Assert.Equal(full ? 736 : 50, seeds.Length);
        Assert.Equal(full ? [83, 812] : [], referenceCapped);

        static (bool ReferenceCapped, string? Mismatch) CompareSeed(
            int seed,
            OperationPlannerOptions referenceOptions,
            OperationPlannerOptions reducedOptions)
        {
            var (schemas, operation) = PlannerFuzzGenerator.Generate(seed);
            var schema = ComposeSchema(schemas);
            OperationPlan referencePlan;
            try
            {
                referencePlan = PlanOperation(schema, operation, referenceOptions);
            }
            catch (OperationPlannerGuardrailException exception)
                when (exception.Reason is OperationPlannerGuardrailReason.MaxExpandedNodesExceeded)
            {
                return (true, null);
            }

            OperationPlan reducedPlan;
            try
            {
                reducedPlan = PlanOperation(schema, operation, reducedOptions);
            }
            catch (OperationPlannerGuardrailException exception)
                when (exception.Reason is OperationPlannerGuardrailReason.MaxExpandedNodesExceeded)
            {
                return (false, $"Seed {seed}: reduced plan exceeded {reducedOptions.MaxExpandedNodes} expansions.");
            }

            var referenceMeasures = PlanMeasures.Measure(referencePlan);
            var reducedMeasures = PlanMeasures.Measure(reducedPlan);
            if (referenceMeasures != reducedMeasures)
            {
                var formatter = new YamlOperationPlanFormatter();
                return (false, $"Seed {seed}: reference {referenceMeasures}, reduced {reducedMeasures}.\n"
                    + $"Reference plan:\n{formatter.Format(referencePlan)}\nReduced plan:\n{formatter.Format(
                        reducedPlan)}");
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plan_Should_UseEmailFromD_When_ApolloLookupCannotEchoEmail(bool reduceOrder)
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
              @fusion__lookup(schema: C, key: "email", field: "cByEmail(email: String!): User",
                map: ["email"], internal: true)
              @fusion__lookup(schema: D, key: "id", field: "dById(id: ID!): User", map: ["id"], internal: true) {
              id: ID! @fusion__field(schema: A) @fusion__field(schema: B) @fusion__field(schema: D)
              email: String! @fusion__field(schema: B, sourceExternal: true) @fusion__field(schema: D)
              b: String @fusion__field(schema: B)
              c: String @fusion__field(schema: C)
              d: String @fusion__field(schema: D)
            }
            """);
        const string operation = "{ user { b c d } }";
        var options = CreateOptions(reduceOrder);

        // act
        var plan = PlanOperation(schema, operation, options);

        // assert
        var c = plan.AllNodes.OfType<OperationExecutionNode>().Single(node => node.SchemaName == "c");
        var d = plan.AllNodes.OfType<OperationExecutionNode>().Single(node => node.SchemaName == "d");
        Assert.Same(d, Assert.Single(c.Dependencies.ToArray()));
        Assert.Equal("cByEmail", GetRootField(c).Name.Value);
        Assert.Contains(GetRootField(d).SelectionSet!.Selections, field => field is FieldNode { Name.Value: "email" });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plan_Should_UseDirectSkuLookup_When_EmailRequiresAnAdditionalDependency(bool reduceOrder)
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
              @fusion__lookup(schema: C, key: "email", field: "cByEmail(email: String!): User",
                map: ["email"], internal: true) {
              id: ID! @fusion__field(schema: A) @fusion__field(schema: Z)
              sku: String! @fusion__field(schema: Z)
              email: String! @fusion__field(schema: A)
              a: String @fusion__field(schema: A)
              c: String @fusion__field(schema: C)
            }
            """);
        const string operation = "{ user { a c } }";
        var options = CreateOptions(reduceOrder);

        // act
        var plan = PlanOperation(schema, operation, options);

        // assert
        var c = plan.AllNodes.OfType<OperationExecutionNode>().Single(node => node.SchemaName == "c");
        var z = plan.AllNodes.OfType<OperationExecutionNode>().Single(node => node.SchemaName == "z");
        Assert.Equal(new PlanMeasures(3, 2, 0), PlanMeasures.Measure(plan));
        Assert.Same(z, Assert.Single(c.Dependencies.ToArray()));
        Assert.Equal("cBySku", GetRootField(c).Name.Value);
        Assert.Contains(GetRootField(z).SelectionSet!.Selections, field => field is FieldNode { Name.Value: "sku" });
    }

    private static FieldNode GetRootField(OperationExecutionNode node)
        => (FieldNode)Utf8GraphQLParser.Parse(node.Operation.Value.Span).Definitions
            .OfType<OperationDefinitionNode>().Single().SelectionSet.Selections.Single();

    private static OperationPlannerOptions CreateOptions(bool reduceOrder)
        => new()
        {
            UseDependencyDepth = true,
            UseExactPruneBound = true,
            ReduceLookupOrder = reduceOrder,
            MaxExpandedNodes = 2_000_000
        };
}
