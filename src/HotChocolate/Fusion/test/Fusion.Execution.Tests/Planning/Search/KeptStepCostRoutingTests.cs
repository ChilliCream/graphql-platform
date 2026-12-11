using HotChocolate.Fusion.Execution.Nodes;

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
        Assert.Equal(new PlanMeasures(2, 2, 0), PlanMeasures.Measure(plan));
        Assert.Single(Assert.Single(plan.IncrementalPlans).AllNodes);
        Assert.Equal(33, cost.PathCost);
    }

    [Fact]
    public void Plan_Should_PriceSiblingDefersAtTheSameLevel_When_TheyShareOnlyTheRootProvider()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query { user(id: ID!): User @lookup }
            type User @key(fields: "id") { id: ID! name: String! }
            """,
            """
            # name: b
            type Query { userById(id: ID!): User @lookup @internal }
            type User @key(fields: "id") { id: ID! email: String! }
            """,
            """
            # name: c
            type Query { userById(id: ID!): User @lookup @internal }
            type User @key(fields: "id") { id: ID! score: Int! }
            """);
        const string operation = """
            { user(id: "1") { name ... @defer(label: "email") { email } ... @defer(label: "score") { score } } }
            """;

        // act
        var (plan, cost) = DependencyDepthTests.PlanWithCost(schema, operation, KeptStepCostTests.CreateOptions());

        // assert
        var root = plan.AllNodes.Single();
        Assert.Equal(new PlanMeasures(3, 2, 0), PlanMeasures.Measure(plan));
        Assert.Equal([root.Id, root.Id], plan.IncrementalPlans.Select(scope =>
            scope.AllNodes.Single().ParentDependencies.ToArray().Single()));
        Assert.Equal(34.5, cost.PathCost);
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

    [Theory]
    [InlineData(true, 5, 67.5)]
    [InlineData(false, 4, 66)]
    public void Plan_Should_PriceRootSplitting_When_AllDeferredWorkIsAbsorbed(
        bool enableSplitting,
        int expectedOperations,
        double expectedCost)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query { product: Product warehouse: Warehouse }
            type Product @key(fields: "id") { id: ID! }
            type Warehouse @key(fields: "id") { id: ID! }
            """,
            """
            # name: b
            type Query { warehouseById(id: ID! @is(field: "id")): Warehouse @lookup @internal }
            type Warehouse @key(fields: "id") { id: ID! shelf: Shelf }
            type Shelf @key(fields: "id") { id: ID! }
            """,
            """
            # name: c
            type Query { shelfById(id: ID! @is(field: "id")): Shelf @lookup @internal }
            type Shelf @key(fields: "id") { id: ID! item: Product }
            type Product @key(fields: "id") { id: ID! }
            """,
            """
            # name: d
            type Query { productById(id: ID! @is(field: "id")): Product @lookup @internal }
            type Product @key(fields: "id") { id: ID! rating: Int! }
            """);
        const string operation = """
            {
              product { rating ... @defer { id } }
              warehouse { shelf { item { rating } } }
            }
            """;
        var options = KeptStepCostTests.CreateOptions();
        options.EnableEntityReuseSplitting = enableSplitting;

        // act
        var (plan, cost) = DependencyDepthTests.PlanWithCost(schema, operation, options);

        // assert
        Assert.Empty(plan.DeliveryGroups);
        Assert.Empty(plan.IncrementalPlans);
        Assert.Equal(new PlanMeasures(expectedOperations, 4, 0), PlanMeasures.Measure(plan));
        Assert.Equal(expectedCost, cost.PathCost);
    }

    [Fact]
    public void Plan_Should_KeepDeferredDependencyChain_When_PromotionWouldLoseItsKeyProvider()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: accounts
            type Query {
                user(id: ID!): User @lookup
            }

            type User @key(fields: "id") {
                id: ID!
                name: String!
                currencyCode: String! @shareable
            }
            """,
            """
            # name: profile
            type Query {
                userById(id: ID!): User @lookup @internal
            }

            type User @key(fields: "id") {
                id: ID!
                bio: String!
                currencyCode: String! @shareable
                regionCode: String!
            }
            """,
            """
            # name: pricing
            type Query {
                userById(id: ID!): User @lookup @internal
            }

            type User @key(fields: "id") {
                id: ID!
                totalSpent(currency: String! @require(field: "currencyCode")): Float!
                shippingFee(region: String! @require(field: "regionCode")): Float!
            }
            """);

        const string operation = """
            query {
                user(id: "1") {
                    name
                    ... @defer {
                        bio
                        totalSpent
                        shippingFee
                    }
                }
            }
            """;
        var baseline = PlanMeasures.Measure(PlanOperation(schema, operation));

        // act
        var plan = PlanOperation(schema, operation, KeptStepCostTests.CreateOptions());

        // assert
        var measures = PlanMeasures.Measure(plan);
        Assert.True(measures.Operations <= baseline.Operations && measures.Depth <= baseline.Depth
            && measures.RepeatedLookups <= baseline.RepeatedLookups, $"{measures} vs {baseline}");
        var accounts = Assert.IsType<OperationExecutionNode>(plan.AllNodes.Single());
        var incremental = plan.IncrementalPlans.Single();
        var operations = incremental.AllNodes.Cast<OperationExecutionNode>().ToArray();
        Assert.Equal(["pricing", "profile"], operations.Select(node => node.SchemaName).Order(StringComparer.Ordinal));
        var profile = operations.Single(node => node.SchemaName == "profile");
        var pricing = operations.Single(node => node.SchemaName == "pricing");
        Assert.Equal(("accounts", accounts.Id), (accounts.SchemaName, profile.ParentDependencies.ToArray().Single()));
        Assert.Same(profile, pricing.Dependencies.ToArray().Single());
    }

    [Theory]
    [InlineData("{ featured { ... on Product { name } ... on Review { rating } } }")]
    [InlineData("query($includeProduct: Boolean!, $includeReview: Boolean!) { featured { ... on Product @include(if: $includeProduct) { name } ... on Review @include(if: $includeReview) { rating } } }")]
    [InlineData("query($includeReview: Boolean!) { featured { ... on Product { name } ... @include(if: $includeReview) { ... on Review { rating } } } }")]
    public void Plan_Should_UseCoveringSchemaWithinBudget_When_NarrowingBranchMakesNoProgress(string operation)
    {
        // arrange
        var schema = CreateCompositeSchema(
            """
            enum fusion__Schema { A B }

            type Query @fusion__type(schema: B) @fusion__type(schema: A) {
              featured: FeaturedItem
                @fusion__field(schema: B, sourceType: "Product!")
                @fusion__field(schema: A)
            }

            type Product @fusion__type(schema: B) @fusion__type(schema: A) {
              id: ID! @fusion__field(schema: B) @fusion__field(schema: A)
              name: String! @fusion__field(schema: B) @fusion__field(schema: A)
            }

            type Review @fusion__type(schema: A) {
              id: ID! @fusion__field(schema: A)
              rating: Int! @fusion__field(schema: A)
            }

            union FeaturedItem
              @fusion__type(schema: A)
              @fusion__unionMember(schema: A, member: "Product")
              @fusion__unionMember(schema: A, member: "Review") = Product | Review
            """);
        var options = KeptStepCostTests.CreateOptions();
        options.MaxExpandedNodes = 100;

        // act
        var plan = PlanOperation(schema, operation, options);

        // assert
        var measures = PlanMeasures.Measure(plan);
        output.WriteLine($"{measures}, {plan.ExpandedNodes} expanded nodes.");
        Assert.Equal(new PlanMeasures(1, 1, 0), measures);
        Assert.Equal("A", Assert.IsType<OperationExecutionNode>(plan.AllNodes.Single()).SchemaName);
        Assert.InRange(plan.ExpandedNodes, 1, 100);
    }
}
