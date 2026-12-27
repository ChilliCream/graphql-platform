namespace HotChocolate.Fusion.Planning;

public sealed class FragmentOnImplementingTypePlanningTests : FusionTestBase
{
    [Fact]
    public void Plan_Should_KeepTypeConditionInRequest_When_InterfaceDoesNotDeclareTheFragmentField()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: orders
            type Query {
              orders: [Order!]!
            }

            type Order {
              nr: Int!
              box: Box
            }

            interface Box {
              sku: String!
            }

            type Crate implements Box @key(fields: "sku") {
              sku: String!
              weight: Int
            }

            type Bag implements Box @key(fields: "sku") {
              sku: String!
              weight: Int
            }
            """,
            """
            # name: labels
            type Query {
              crateBySku(sku: String!): Crate @lookup @internal
              bagBySku(sku: String!): Bag @lookup @internal
            }

            interface Box {
              label: String
            }

            type Crate implements Box {
              sku: String!
              label: String
            }

            type Bag implements Box {
              sku: String!
              label: String
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                nr
                box {
                  sku
                  label
                  ... on Crate {
                    weight
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }
}
