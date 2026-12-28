using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Types;

namespace HotChocolate.Fusion.Planning;

public sealed class ConditionalRequirementRootStepPlanningTests : FusionTestBase
{
    [Fact]
    public void PlanOperation_Should_RequestRootFieldOnce_When_RequiringFieldIsIncludedByVariable()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($withCost: Boolean!) {
              orders {
                nr
                half {
                  __typename
                  sku
                  boxCost @include(if: $withCost)
                }
              }
            }
            """);

        // assert
        Assert.Single(plan.AllNodes.OfType<OperationExecutionNode>(), node => node.SchemaName == "orders");
    }

    [Fact]
    public void PlanOperation_Should_RequestRootFieldOnce_When_RequiringFieldIsIncludedAndKeyIsNotSelected()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($withCost: Boolean!) {
              orders {
                nr
                half {
                  __typename
                  boxCost @include(if: $withCost)
                }
              }
            }
            """);

        // assert
        Assert.Single(plan.AllNodes.OfType<OperationExecutionNode>(), node => node.SchemaName == "orders");
    }

    private static FusionSchemaDefinition CreateSchema()
        => ComposeSchema(
            """
            # name: orders
            type Query {
              orders: [Order!]!
            }

            type Order {
              nr: Int!
              half: Box @provides(fields: "... on Crate { weight }")
              box: Box @provides(fields: "... on Crate { weight } ... on Bag { weight }")
            }

            interface Box {
              sku: String!
            }

            type Crate implements Box @key(fields: "sku") {
              sku: String!
              weight: Int @external
            }

            type Bag implements Box @key(fields: "sku") {
              sku: String!
              weight: Int @external
            }
            """,
            """
            # name: shipping
            type Query {
              crateBySku(sku: String!): Crate @lookup @internal
              bagBySku(sku: String!): Bag @lookup @internal
            }

            interface Box {
              boxCost(weight: Int): String
            }

            type Crate implements Box @key(fields: "sku") {
              sku: String!
              boxCost(weight: Int @require(field: "weight")): String
            }

            type Bag implements Box @key(fields: "sku") {
              sku: String!
              boxCost(weight: Int @require(field: "weight")): String
            }
            """,
            """
            # name: inventory
            type Query {
              crateBySku(sku: String!): Crate @lookup @internal
              bagBySku(sku: String!): Bag @lookup @internal
            }

            type Crate @key(fields: "sku") {
              sku: String!
              weight: Int
            }

            type Bag @key(fields: "sku") {
              sku: String!
              weight: Int
            }
            """);
}
