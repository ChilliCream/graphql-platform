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
}
