using HotChocolate.Fusion.Types;

namespace HotChocolate.Fusion.Planning;

public sealed class RequirementTypedPathPlanningTests : FusionTestBase
{
    [Fact]
    public void Plan_Should_FetchFieldsInSeparateOperations_When_OneFieldHasATypeCondition()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                holderPrice
                price
                note
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchFieldsInOneOperation_When_TheyHaveTheSameTypeCondition()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                holderPrice
                holderPoints
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchFieldsInOneOperation_When_ChoiceMatchesEveryPossibleType()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                eitherPrice
                price
                note
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchFieldsInOneOperation_When_TheyAreInTheSameDeferFragment()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                id
                ... @defer {
                  holderPrice
                  price
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchFieldsInOneOperation_When_RequiringSchemaIsApolloFederation()
    {
        // arrange
        var schema = CreateApolloSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                holderPrice
                price
                note
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchSeparateOperationsTogether_When_RootListIsInTheRequiringSchema()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: prices
            type Query {
              orders: [Order!]!
              orderById(id: ID!): Order @lookup @internal
            }

            type Order @key(fields: "id") {
              id: ID!
              price(weight: Int! @require(field: "weight")): Int
              holderPrice(discount: Int! @require(field: "holder<Customer>.discount")): Int
            }

            type Customer {
              discount: Int! @external
            }
            """,
            """
            # name: orders
            type Query {
              orderById(id: ID!): Order @lookup @internal
            }

            type Order @key(fields: "id") {
              id: ID!
              weight: Int!
              holder: Holder!
            }

            interface Holder {
              id: ID!
            }

            type Customer implements Holder {
              id: ID!
              discount: Int!
            }

            type Company implements Holder {
              id: ID!
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                holderPrice
                price
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchFieldsInSeparateOperations_When_OnlyOneArgumentNeedsTheTypedContext()
    {
        // arrange
        var schema = ComposeSchema(
            """
            type Query {
              accounts: [Account!]!
              orderById(id: ID!): Order @lookup @internal
            }

            union Account @context(name: "account") = User | Organization

            type User {
              locale: String!
              orders: [Order!]!
            }

            type Organization {
              name: String!
            }

            type Order @key(fields: "id") {
              id: ID!
              total(locale: String! @require(field: "$account<User>.locale")): String
              greeting(locale: String @require(field: "$account<User>.locale")): String
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              accounts {
                ... on User {
                  orders {
                    total
                    greeting
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    private static FusionSchemaDefinition CreateSchema()
        => ComposeSchema(
            """
            # name: orders
            type Query {
              orders: [Order!]!
            }

            type Order @key(fields: "id") {
              id: ID!
              customer: Customer!
              holder: Holder!
            }

            interface Holder {
              id: ID!
            }

            type Customer implements Holder @key(fields: "id") {
              id: ID!
            }

            type Company implements Holder {
              id: ID!
              rate: Int!
            }
            """,
            """
            # name: prices
            type Query {
              orderById(id: ID!): Order @lookup @internal
              customerById(id: ID!): Customer @lookup @internal
            }

            type Order @key(fields: "id") {
              id: ID!
              note: String
              price(discount: Int! @require(field: "customer.discount")): Int
              holderPrice(discount: Int! @require(field: "holder<Customer>.discount")): Int
              holderPoints(level: Int! @require(field: "holder<Customer>.level")): Int
              eitherPrice(
                value: Int! @require(field: "holder<Customer>.discount | holder<Company>.rate")): Int
            }

            type Customer @key(fields: "id") {
              id: ID!
              discount: Int!
              level: Int!
            }

            type Company {
              rate: Int! @external
            }
            """);

    private static FusionSchemaDefinition CreateApolloSchema()
        => ComposeSchema(
            """
            # name: orders
            extend schema
              @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

            type Query {
              orders: [Order!]!
            }

            type Order @key(fields: "id") {
              id: ID!
              customer: Customer!
              holder: Holder!
            }

            interface Holder {
              id: ID!
            }

            type Customer implements Holder @key(fields: "id") {
              id: ID!
              discount: Int!
            }

            type Company implements Holder @key(fields: "id") {
              id: ID!
            }
            """,
            """
            # name: prices
            extend schema
              @link(
                url: "https://specs.apollo.dev/federation/v2.3"
                import: ["@key", "@external", "@requires"])

            type Order @key(fields: "id") {
              id: ID!
              customer: Customer! @external
              holder: Holder! @external
              note: String
              price: Int @requires(fields: "customer { discount }")
              holderPrice: Int @requires(fields: "holder { ... on Customer { discount } }")
            }

            interface Holder {
              id: ID!
            }

            type Customer implements Holder @key(fields: "id") {
              id: ID!
              discount: Int! @external
            }

            type Company implements Holder @key(fields: "id") {
              id: ID!
            }
            """);
}
