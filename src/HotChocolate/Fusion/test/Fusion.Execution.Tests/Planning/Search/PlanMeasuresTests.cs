using HotChocolate.Fusion.Execution.Nodes;

namespace HotChocolate.Fusion.Planning.Search;

public sealed class PlanMeasuresTests : FusionTestBase
{
    [Fact]
    public void Measure_Should_FollowBatchMembers_When_AFetchDependsOnTheGroup()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query { userById(id: ID!): User @lookup }
            type User { id: ID! }
            """,
            """
            # name: b
            type Query { lookupUser(id: ID!): User @lookup @internal }
            type User { id: ID! first: String second: String }
            """,
            """
            # name: c
            type Query { lookupUser(id: ID!): User @lookup @internal }
            type User { id: ID! third(arg: String @require(field: "first")): String }
            """);
        var plan = PlanOperation(
            schema,
            """
            {
              left: userById(id: "1") { first third }
              right: userById(id: "2") { second }
            }
            """);

        // act
        var measures = PlanMeasures.Measure(plan);

        // assert
        var batch = Assert.Single(plan.AllNodes.OfType<OperationBatchExecutionNode>());
        var dependent = Assert.Single(plan.AllNodes.OfType<OperationExecutionNode>(), node => node.SchemaName == "c");
        Assert.Same(batch, dependent.Dependencies.ToArray().Single(node => node is OperationBatchExecutionNode));
        Assert.Equal(2, batch.Operations.Length);
        Assert.Equal(new PlanMeasures(4, 3, 0), measures);
    }

    [Fact]
    public void Measure_Should_FollowApolloRequirement_When_TheProviderEdgeIsMissing()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: products
            extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])
            type Query { products: [Product] }
            type Product @key(fields: "id") { id: ID! dimensions: [Int!] }
            """,
            """
            # name: geometry
            extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@external", "@requires"])
            type Product @key(fields: "id") { id: ID! dimensions: [Int!] @external volume: Int! @requires(fields: "dimensions") }
            """,
            """
            # name: metrics
            extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@external", "@requires"])
            type Product @key(fields: "id") { id: ID! volume: Int! @external weight: Int @requires(fields: "volume") }
            """,
            """
            # name: shipping
            extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@external", "@requires"])
            type Product @key(fields: "id") { id: ID! weight: Int @external estimate: Int @requires(fields: "weight") }
            """);
        var plan = PlanOperation(schema, "{ products { weight estimate } }");
        var metrics = plan.AllNodes.Single(node => node.SchemaName == "metrics");
        var shipping = plan.AllNodes.OfType<ApolloOperationExecutionNode>().Single(node => node.SchemaName == "shipping");
        var incomplete = ApolloOperationExecutionNode.CreateFromParser(
            shipping.Id, shipping.Operation, shipping.Lookup.EntityTypeName, shipping.SchemaName!, shipping.Target,
            shipping.Requirements.ToArray(), shipping.ForwardedVariables.ToArray(), shipping.ResultSelectionSet,
            shipping.Conditions.ToArray(), shipping.ConditionAlternatives.ToArray(), shipping.RequiresFileUpload, schema);
        foreach (var dependency in shipping.Dependencies)
        {
            if (!ReferenceEquals(dependency, metrics))
            {
                incomplete.AddDependency(dependency);
            }
        }
        incomplete.Seal();
        var missingEdge = OperationPlan.Create(plan.Operation, plan.RootNodes, plan.AllNodes.Replace(shipping, incomplete),
            plan.DeliveryGroups, plan.IncrementalPlans, plan.Policies, plan.SearchSpace, plan.ExpandedNodes);

        // act
        var recorded = PlanMeasures.Measure(plan);
        var inferred = PlanMeasures.Measure(missingEdge);

        // assert
        Assert.Contains(metrics, shipping.Dependencies.ToArray());
        Assert.Equal(new PlanMeasures(4, 4, 0), recorded);
        Assert.Equal(recorded, inferred);
    }
}
