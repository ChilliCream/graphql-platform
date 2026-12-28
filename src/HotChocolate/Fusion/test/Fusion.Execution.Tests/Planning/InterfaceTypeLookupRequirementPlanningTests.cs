namespace HotChocolate.Fusion.Planning;

public sealed class InterfaceTypeLookupRequirementPlanningTests : FusionTestBase
{
    [Fact]
    public void Plan_Should_UseTheLookupOfEachType_When_InterfaceFieldReturnsTypesThatNeedALookupEach()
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
            }

            type Bag implements Box @key(fields: "sku") {
              sku: String!
            }
            """,
            """
            # name: inventory
            type Query {
              crateBySku(sku: String!): Crate @lookup @internal
              bagBySku(sku: String!): Bag @lookup @internal
            }

            type Crate {
              sku: String!
              weight: Int
            }

            type Bag {
              sku: String!
              weight: Int
            }
            """,
            """
            # name: shipping
            type Query {
              crateBySku(sku: String!): Crate @lookup @internal
              bagBySku(sku: String!): Bag @lookup @internal
            }

            interface Box {
              boxCost: String
            }

            type Crate implements Box {
              sku: String!
              boxCost(weight: Int @require(field: "weight")): String
            }

            type Bag implements Box {
              sku: String!
              boxCost(weight: Int @require(field: "weight")): String
            }
            """);

        // act
        var plan = PlanOperation(schema, "{ orders { nr box { sku boxCost } } }");

        // assert
        MatchSnapshot(plan);
    }
}
