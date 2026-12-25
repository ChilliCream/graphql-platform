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
    public void Plan_Should_ReadRequirementsInOneOperation_When_RootListIsInTheRequiringSchema()
    {
        // arrange
        var schema = CreateSchemaWithRootListInRequiringSchema();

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
    public void Plan_Should_ReadRequirementsInSeparateOperations_When_OnlyTheOtherFieldIsConditional()
    {
        // arrange
        var schema = CreateSchemaWithRootListInRequiringSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($include: Boolean!) {
              orders {
                price @include(if: $include)
                holderPrice
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_KeepConditionOnSeparateOperations_When_BothFieldsAreConditional()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($include: Boolean!) {
              orders {
                price @include(if: $include)
                holderPrice @include(if: $include)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ListConditionOnce_When_FieldAndItsFragmentHaveTheSameCondition()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($include: Boolean!) {
              orders {
                ... @include(if: $include) {
                  price
                  holderPrice @include(if: $include)
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_KeepConditionOnSharedOperation_When_FieldsHaveTheSameTypeCondition()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($include: Boolean!) {
              firstOrder {
                ... @include(if: $include) {
                  holderPrice
                  holderPoints
                }
              }
              other: firstOrder {
                holderPrice
                holderPoints
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchOtherOrderWithoutCondition_When_FieldWithTypedPathIsPlannedSecond()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($include: Boolean!) {
              firstOrder {
                ... @include(if: $include) {
                  price
                  holderPrice
                  factorPrice
                }
              }
              other: firstOrder {
                price
                factorPrice
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchOtherOrderWithoutCondition_When_FieldWithTypedPathIsPlannedLast()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($include: Boolean!) {
              firstOrder {
                ... @include(if: $include) {
                  holderPrice
                  price
                  factorPrice
                }
              }
              other: firstOrder {
                price
                factorPrice
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchOtherOrderWithoutCondition_When_FieldWithTypedPathIsPlannedFirst()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($include: Boolean!) {
              firstOrder {
                ... @include(if: $include) {
                  price
                  factorPrice
                  holderPrice
                }
              }
              other: firstOrder {
                price
                factorPrice
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchNestedOrderOnce_When_ItsFieldHasATypeCondition()
    {
        // arrange
        var schema = CreateSchemaWithNestedOrder();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($include: Boolean!) {
              firstOrder {
                id
                ... @include(if: $include) {
                  holderOrder {
                    id
                    tariff
                    holderPrice
                  }
                }
              }
              other: firstOrder {
                id
                holderOrder {
                  id
                  tariff
                  holderPrice
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchNestedOrderInSeparateOperations_When_ItIsSelectedAgainUnderAnotherCondition()
    {
        // arrange
        var schema = CreateSchemaWithNestedOrder();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($include: Boolean!, $includeAgain: Boolean!) {
              firstOrder {
                id
                ... @include(if: $include) {
                  tariff
                  holderOrder {
                    id
                    holderPrice
                  }
                  ... @include(if: $includeAgain) {
                    holderOrder {
                      id
                      holderPrice
                    }
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchWeightsInTheSameStep_When_NestedOrderIsConditional()
    {
        // arrange
        var schema = CreateSchemaWithNestedOrder();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($include: Boolean!) {
              firstOrder {
                id
                holderOrder {
                  id
                  ... @include(if: $include) {
                    weight
                    seal
                    holderPrice
                  }
                }
              }
              other: firstOrder {
                id
                holderOrder {
                  id
                  weight
                  seal
                  holderPrice
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchFieldsInOneOperation_When_ConditionalFieldsHaveNoTypeCondition()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($include: Boolean!) {
              firstOrder {
                ... @include(if: $include) {
                  price
                  note
                }
              }
              other: firstOrder {
                price
                note
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchFieldsInSeparateOperations_When_RootFieldIsDeferred()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              ... @defer {
                orders {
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
    public void Plan_Should_FetchStockInSecondStep_When_ItsKeyIsNextToAFieldWithATypeCondition()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: orders
            type Query {
              orders: [Order!]!
            }

            type Order @key(fields: "id") {
              id: ID!
              sku: ID! @shareable
              discount: Int!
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
            """,
            """
            # name: prices
            type Query {
              orderById(id: ID!): Order @lookup @internal
            }

            type Order @key(fields: "id") {
              id: ID!
              sku: ID! @shareable
              price(discount: Int! @require(field: "discount")): Int
              holderPrice(discount: Int! @require(field: "holder<Customer>.discount")): Int
            }

            type Customer {
              discount: Int! @external
            }
            """,
            """
            # name: stocks
            type Query {
              orderBySku(sku: ID!): Order @lookup @internal
            }

            type Order @key(fields: "sku") {
              sku: ID!
              stock: Int
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                holderPrice
                stock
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

    [Theory]
    [InlineData("weight", false)]
    [InlineData("holder.id", false)]
    [InlineData("holder<Customer>.id", true)]
    [InlineData("holder<Customer>.id | holder<Company>.id", true)]
    [InlineData("$account.locale", false)]
    [InlineData("$account<User>.locale", true)]
    public void HasTypeConditionsInRequirements_Should_TellWhetherAMapHasATypeCondition_When_SchemaIsCreated(
        string map,
        bool expected)
    {
        // arrange
        const string sourceSchema =
            """
            type Query {
              accounts: [Account!]!
              orderById(id: ID!): Order @lookup @internal
            }

            interface Account @context(name: "account") {
              locale: String
            }

            type User implements Account {
              locale: String
              orders: [Order!]!
            }

            type Order @key(fields: "id") {
              id: ID!
              price(value: String @require(field: "MAP")): Int
            }

            type Customer {
              id: String @external
            }

            type Company {
              id: String @external
            }
            """;
        const string otherSourceSchema =
            """
            type Query {
              orderById(id: ID!): Order @lookup @internal
            }

            type Order @key(fields: "id") {
              id: ID!
              weight: String
              holder: Holder!
            }

            interface Holder {
              id: String
            }

            type Customer implements Holder {
              id: String
            }

            type Company implements Holder {
              id: String
            }
            """;

        // act
        var schema = ComposeSchema(sourceSchema.Replace("MAP", map), otherSourceSchema);

        // assert
        Assert.Equal(expected, schema.HasTypeConditionsInRequirements);
    }

    private static FusionSchemaDefinition CreateSchema()
        => ComposeSchema(
            """
            # name: orders
            type Query {
              orders: [Order!]!
              firstOrder: Order!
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
              factorPrice(factor: Int! @require(field: "customer.factor")): Int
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
            """,
            """
            # name: factors
            type Query {
              customerById(id: ID!): Customer @lookup @internal
            }

            type Customer @key(fields: "id") {
              id: ID!
              factor: Int!
            }
            """);

    private static FusionSchemaDefinition CreateSchemaWithRootListInRequiringSchema()
        => ComposeSchema(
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

    private static FusionSchemaDefinition CreateSchemaWithNestedOrder()
        => ComposeSchema(
            """
            # name: orders
            type Query {
              firstOrder: Order!
              orderById(id: ID!): Order @lookup @internal
              customerById(id: ID!): Customer @lookup @internal
            }

            type Order @key(fields: "id") {
              id: ID!
              weight: Int
              customer: Customer @shareable
              holder: Holder
            }

            interface Holder {
              id: ID!
            }

            type Customer implements Holder @key(fields: "id") {
              id: ID!
              boss: Holder
            }

            type Company implements Holder {
              id: ID!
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
              zone: Int
              holderOrder(discount: Int @require(field: "holder<Customer>.discount")): Order
              holderPrice(discount: Int @require(field: "holder<Customer>.discount")): Int
            }

            type Customer @key(fields: "id") {
              id: ID!
              discount: Int
              badge(boss: ID @require(field: "boss<Customer>.id")): String @shareable
            }
            """,
            """
            # name: tariffs
            type Query {
              orderById(id: ID!): Order @lookup @internal
            }

            type Order @key(fields: "id") {
              id: ID!
              tariff(zone: Int @require(field: "zone")): Int
            }
            """,
            """
            # name: seals
            type Query {
              orderByBadge(badge: String @is(field: "customer.badge")): Order @lookup @internal
            }

            type Order {
              customer: Customer @shareable
              seal: String
            }

            type Customer {
              badge: String @shareable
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
