using HotChocolate.Fusion.Types;

namespace HotChocolate.Fusion.Planning;

public sealed class RequirementOnInterfaceFieldPlanningTests : FusionTestBase
{
    [Fact]
    public void Plan_Should_ReadRequiredFieldInObjectTypeFragments_When_InterfaceDoesNotDeclareIt()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: orders
            type Query {
              orders: [Order]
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
            # name: shipping
            type Query {
              crateBySku(sku: String!): Crate @lookup @internal
              bagBySku(sku: String!): Bag @lookup @internal
            }

            interface Box {
              boxCost: String
            }

            type Crate implements Box @key(fields: "sku") {
              sku: String!
              boxCost(w: Int @require(field: "weight")): String
            }

            type Bag implements Box @key(fields: "sku") {
              sku: String!
              boxCost(w: Int @require(field: "weight")): String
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
                  boxCost
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadRequiredFieldWithoutTypeCondition_When_InterfaceDeclaresIt()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: orders
            type Query {
              orders: [Order]
            }

            type Order {
              nr: Int!
              box: Box
            }

            interface Box {
              sku: String!
              weight: Int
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
            # name: shipping
            type Query {
              crateBySku(sku: String!): Crate @lookup @internal
              bagBySku(sku: String!): Bag @lookup @internal
            }

            interface Box {
              boxCost: String
            }

            type Crate implements Box @key(fields: "sku") {
              sku: String!
              boxCost(w: Int @require(field: "weight")): String
            }

            type Bag implements Box @key(fields: "sku") {
              sku: String!
              boxCost(w: Int @require(field: "weight")): String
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
                  boxCost
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadRequiredFieldWithLookup_When_ParentSourceSchemaDoesNotOwnIt()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: orders
            type Query {
              orders: [Order]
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
            """,
            """
            # name: inventory
            type Query {
              crateBySku(sku: String!): Crate @lookup @internal
            }

            type Crate @key(fields: "sku") {
              sku: String!
              weight: Int
            }
            """,
            """
            # name: shipping
            type Query {
              crateBySku(sku: String!): Crate @lookup @internal
            }

            interface Box {
              boxCost: String
            }

            type Crate implements Box @key(fields: "sku") {
              sku: String!
              boxCost(w: Int @require(field: "weight")): String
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
                  boxCost
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchFragmentFieldInLookupOfItsType_When_FieldHasRequirement()
    {
        // arrange
        var schema = CreateInterfaceLookupSchema();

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
                    crateOnly
                    boxCost
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadRequiredFieldForEachType_When_LookupReturnsInterface()
    {
        // arrange
        var schema = CreateInterfaceLookupSchema();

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
                  boxCost
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    private static FusionSchemaDefinition CreateInterfaceLookupSchema()
        => ComposeSchema(
            """
            # name: orders
            type Query {
              orders: [Order]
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
            # name: shipping
            type Query {
              boxBySku(sku: String!): Box @lookup @internal
            }

            interface Box {
              label: String
              boxCost: String
            }

            type Crate implements Box @key(fields: "sku") {
              sku: String!
              label: String
              crateOnly: String
              boxCost(w: Int @require(field: "weight")): String
            }

            type Bag implements Box @key(fields: "sku") {
              sku: String!
              label: String
              boxCost(w: Int @require(field: "weight")): String
            }
            """);
}
