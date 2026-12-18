using HotChocolate.Fusion.Execution.Nodes;

namespace HotChocolate.Fusion.Planning;

public class ResultSelectionSetPlanningTests : FusionTestBase
{
    [Fact]
    public void Plan_Should_KeepChildSelections_When_ImplementingObjectFieldCanMerge()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query {
              content: Content
              userById(id: ID!): User @lookup
            }

            interface Content {
              author: User
            }

            type Article implements Content @key(fields: "id") {
              id: ID!
              author: User @shareable
            }

            type User @key(fields: "id") {
              id: ID!
              name: String
            }
            """,
            """
            # name: b
            type Query {
              articleById(id: ID!): Article @lookup
            }

            type Article @key(fields: "id") {
              id: ID!
              author: User @shareable
            }

            type User @key(fields: "id") {
              id: ID!
            }
            """);

        // act
        var plan = PlanOperation(schema, "{ content { author { name } } }");

        // assert
        var node = Assert.IsType<OperationExecutionNode>(Assert.Single(plan.RootNodes));
        Assert.Equal(
            "{ content { __typename author { name } } }",
            node.ResultSelectionSet.ToString());
    }
}
