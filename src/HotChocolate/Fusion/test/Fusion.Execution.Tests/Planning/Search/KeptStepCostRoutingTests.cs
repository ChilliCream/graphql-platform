namespace HotChocolate.Fusion.Planning.Search;

public sealed class KeptStepCostRoutingTests(ITestOutputHelper output) : FusionTestBase
{
    [Fact]
    public void Plan_Should_FinishWithinBudget_When_KeyRequirementRecurs()
    {
        // arrange
        var schema = ComposeSchema(
            """
            type Query { topProducts: [Product!] }
            type Product @key(fields: "id") { id: ID! region: String! }
            """,
            """
            type Query { productById(id: ID!): Product @lookup @internal }
            type Product { id: ID! sku(region: String! @require(field: "region")): String! @shareable }
            """,
            """
            type Query { productBySku(sku: String!): Product @lookup @internal }
            type Product { sku: String! name: String! }
            """);
        const string operation = "{ topProducts { id name } }";
        var baseline = PlanOperation(schema, operation);
        var options = KeptStepCostTests.CreateOptions();
        options.MaxExpandedNodes = 100;

        // act
        var plan = PlanOperation(schema, operation, options);

        // assert
        Assert.Equal(new PlanMeasures(3, 3, 0), PlanMeasures.Measure(baseline));
        Assert.Equal(PlanMeasures.Measure(baseline), PlanMeasures.Measure(plan));
        output.WriteLine($"{PlanMeasures.Measure(plan)}, {plan.ExpandedNodes} expanded nodes.");
        Assert.InRange(plan.ExpandedNodes, 1, 100);
    }

    [Fact]
    public void Plan_Should_PreferFewerKeptOperations_When_PolicySeparatesLookups()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query { products: [Product!]! @shareable product(id: ID!): Product @lookup @internal }
            type Product @key(fields: "id") { id: ID! open: String! }
            """,
            """
            # name: b
            type Query { products: [Product!]! @shareable productById(id: ID!): Product @lookup @internal }
            type Product @key(fields: "id") { id: ID! price: Float! @authenticated }
            """);
        const string operation = "{ a: products { price open } b: products { price open } }";

        // act
        var (plan, cost) = DependencyDepthTests.PlanWithCost(schema, operation, KeptStepCostTests.CreateOptions());

        // assert
        Assert.Equal(new PlanMeasures(2, 2, 0), PlanMeasures.Measure(plan));
        Assert.Equal(33, cost.PathCost);
    }

    [Fact]
    public void Plan_Should_NotChargeDroppedProducer_When_DeferringMutationResult()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query { user(id: ID!): User @lookup }
            type Mutation { createUser(name: String!): User! }
            type User @key(fields: "id") { id: ID! name: String! }
            """,
            """
            # name: b
            type Query { userById(id: ID!): User @lookup }
            type User @key(fields: "id") { id: ID! email: String! }
            """);
        const string operation = """
            mutation { createUser(name: "test") { name ... @defer { email } } }
            """;

        // act
        var (plan, cost) = DependencyDepthTests.PlanWithCost(schema, operation, KeptStepCostTests.CreateOptions());

        // assert
        Assert.Equal(new PlanMeasures(1, 1, 0), PlanMeasures.Measure(plan));
        Assert.Single(Assert.Single(plan.IncrementalPlans).AllNodes);
        Assert.Equal(33, cost.PathCost);
    }

    [Fact]
    public void Plan_Should_NotChargeIncrementalFetch_When_DescriptorIsAbsorbed()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query { users: [User!]! }
            type User @key(fields: "id") { id: ID! }
            """,
            """
            # name: b
            type Query { userById(id: ID!): User @lookup }
            type User @key(fields: "id") { id: ID! }
            """);
        const string operation = "{ users { ... @defer { id } } }";

        // act
        var (plan, cost) = DependencyDepthTests.PlanWithCost(schema, operation, KeptStepCostTests.CreateOptions());

        // assert
        Assert.Equal(new PlanMeasures(1, 1, 0), PlanMeasures.Measure(plan));
        Assert.Empty(plan.IncrementalPlans);
        Assert.Empty(plan.DeliveryGroups);
        Assert.Equal(16.5, cost.PathCost);
    }
}
