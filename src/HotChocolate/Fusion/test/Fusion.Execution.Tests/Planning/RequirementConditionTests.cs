using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Types;

namespace HotChocolate.Fusion.Planning;

public sealed class RequirementConditionTests : FusionTestBase
{
    [Fact]
    public void Plan_Should_LoadRequirementPerCondition_When_FieldIsSelectedTwiceWithDifferentConditions()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                y: label @include(if: $b)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_LoadRequirementPerCondition_When_FieldsOfTwoSchemasShareTheRequirement()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                y: tag @include(if: $b)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_CarryConditionThroughRequirementChain_When_LastFieldOfChainIsConditional()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                y: seal @include(if: $b)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_CarryConditionThroughRequirementChain_When_FirstFieldOfChainIsConditional()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: seal @include(if: $a)
                y: label @include(if: $b)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_LoadRequirementUnconditionally_When_RequirementChainIsSharedWithConditionalField()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                y: seal
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_SplitLookupsOfOneSchema_When_EveryPlanOfTheFirstSearchIsCyclic()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                id
                x: banner
                y: seal
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ConditionEveryLookup_When_FieldsOfRequirementChainShareCondition()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              items {
                id
                x: banner @include(if: $a)
                y: seal @include(if: $a)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_SearchOnce_When_FirstSearchFindsPlan()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                id
                x: banner
              }
            }
            """);

        // assert
        Assert.Equal(9, plan.ExpandedNodes);
    }

    [Fact]
    public void Plan_Should_NotDelayRequirementChain_When_ConditionalFieldMatchesKeyLookup()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              items {
                id
                x: seal @include(if: $a)
                y: tax @include(if: $a)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_InlineFieldIntoKeyLookup_When_NoFieldIsConditional()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                id
                x: seal
                y: tax
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_KeepIdenticalLookupsApart_When_MergeWouldMakePlanDeeper()
    {
        // arrange
        var schema = CreateOrderSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              orders {
                id
                fee @include(if: $a)
                shipping @include(if: $a)
                buyer {
                  id
                  discount @include(if: $a)
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_MergeIdenticalConditionalLookups_When_PlanDoesNotGetDeeper()
    {
        // arrange
        var schema = CreateOrderSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              orders {
                id
                fee @include(if: $a)
                bprice @include(if: $a)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ConditionLookup_When_ClientFieldAndReaderShareCondition()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: stock @skip(if: $a) @include(if: $b)
                y: tag @skip(if: $a)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_NotConditionLookup_When_ReadersHaveDifferentConditions()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: stock @skip(if: $a) @include(if: $b)
                y: tag @skip(if: $a)
                z: banner @include(if: $b)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_NotConditionLookup_When_SecondClientFieldHasOtherCondition()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: stock @skip(if: $a) @include(if: $b)
                y: tag @skip(if: $a)
                z: sku @include(if: $b)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_NotConditionLookup_When_FieldWithRequirementIsInlinedWithoutCondition()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              items {
                id
                x: note @include(if: $a)
                y: rank
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_NotConditionLookup_When_OperationHasDeferredFragment()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: stock @skip(if: $a) @include(if: $b)
                y: tag @skip(if: $a)
                ... @defer {
                  z: ownerName
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_NotConditionLookup_When_ProtectedFieldReadsIt()
    {
        // arrange
        var schema = CreatePolicySchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: stock @skip(if: $a) @include(if: $b)
                y: tag @skip(if: $a)
                z: closed
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ConditionLookup_When_ProtectedFieldSharesCondition()
    {
        // arrange
        var schema = CreatePolicySchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: stock @skip(if: $a) @include(if: $b)
                z: closed @skip(if: $a)
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_NotConditionLookup_When_ContextRequirementReadsIt()
    {
        // arrange
        var schema = CreateContextSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              me {
                id
                name @skip(if: $a) @include(if: $b)
                discount @include(if: $b)
                orders {
                  id
                  amount
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_NotConditionLookup_When_NodeFieldReadsIt()
    {
        // arrange
        var schema = CreateNodeSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!, $b: Boolean!) {
              node(id: "1") {
                ... on Item {
                  x: stock @skip(if: $a) @include(if: $b)
                  y: label @include(if: $b)
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_KeepUnconditionalRequirement_When_DeferredFieldsHaveDifferentConditions()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              items {
                id
                ... @defer {
                  x: banner @include(if: $a)
                  y: tag
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_EqualPlanOfPlainFragment_When_DeferIsDisabled()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var disabledDefer = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                ... @defer(if: false) {
                  y: tag
                }
              }
            }
            """);
        var plainFragment = PlanOperation(
            schema,
            """
            query($a: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                ... {
                  y: tag
                }
              }
            }
            """);

        // assert
        var formatter = new YamlOperationPlanFormatter();
        Assert.Equal(formatter.Format(plainFragment), formatter.Format(disabledDefer));
    }

    private static FusionSchemaDefinition CreateSchema()
        => ComposeSchema(
            """
            # name: b
            type Query {
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              ownerName: String
              stock: String
              sku: String! @shareable
            }
            """,
            """
            # name: c
            type Query {
              items: [Item!]!
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              title: String
              label(name: String @require(field: "ownerName")): String!
              seal(banner: String @require(field: "banner")): String!
            }
            """,
            """
            # name: e
            type Query {
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              tag(name: String @require(field: "ownerName")): String!
              note: String
              rank(title: String @require(field: "title")): String
              banner(label: String @require(field: "label")): String!
              tax(price: String @require(field: "price")): String!
            }
            """,
            """
            # name: h
            type Query {
              itemBySku(sku: String!): Item @lookup @internal
            }

            type Item @key(fields: "sku") {
              sku: String!
              price: String
            }
            """);

    private static FusionSchemaDefinition CreateOrderSchema()
        => ComposeSchema(
            """
            # name: a
            type Query {
              orderById(id: String!): Order @lookup @internal
              customerById(id: String!): Customer @lookup @internal
              addressById(id: String!): Address @lookup @internal
            }

            type Order @key(fields: "id") {
              id: String!
              shipping(zone: Int @require(field: "customer.address.zone")): Int
              price(discount: Int @require(field: "customer.discount")): Int
              bprice(discount: Int @require(field: "buyer.discount")): Int
            }

            type Customer @key(fields: "id") {
              id: String!
              discount: Int
            }

            type Address @key(fields: "id") {
              id: String!
              zone: Int
            }
            """,
            """
            # name: b
            type Query {
              orders: [Order!]!
              customerById(id: String!): Customer @lookup @internal
            }

            type Order @key(fields: "id") {
              id: String!
              customer: Customer
            }

            type Customer @key(fields: "id") {
              id: String!
              address: Address @shareable
            }

            type Address @key(fields: "id") {
              id: String!
            }
            """,
            """
            # name: d
            type Query {
              orderById(id: String!): Order @lookup @internal
            }

            type Order @key(fields: "id") {
              id: String!
              buyer: Customer
            }

            type Customer @key(fields: "id") {
              id: String!
              address: Address @shareable
            }

            type Address @key(fields: "id") {
              id: String!
            }
            """,
            """
            # name: e
            type Query {
              orderById(id: String!): Order @lookup @internal
            }

            type Order @key(fields: "id") {
              id: String!
              fee(discount: Int @require(field: "customer.discount")): Int
              bfee(discount: Int @require(field: "buyer.discount")): Int
            }
            """);

    private static FusionSchemaDefinition CreatePolicySchema()
        => ComposeSchema(
            """
            # name: b
            type Query {
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              ownerName: String
              stock: String
              secret: String @authenticated
            }

            directive @authenticated on FIELD_DEFINITION | OBJECT | INTERFACE | ENUM | SCALAR
            """,
            """
            # name: c
            type Query {
              items: [Item!]!
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              label(name: String @require(field: "ownerName")): String!
              hidden(name: String @require(field: "ownerName")): String @authenticated
            }

            directive @authenticated on FIELD_DEFINITION | OBJECT | INTERFACE | ENUM | SCALAR
            """,
            """
            # name: e
            type Query {
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              tag(name: String @require(field: "ownerName")): String!
              closed(name: String @require(field: "ownerName")): String @authenticated
            }

            directive @authenticated on FIELD_DEFINITION | OBJECT | INTERFACE | ENUM | SCALAR
            """);

    private static FusionSchemaDefinition CreateContextSchema()
        => ComposeSchema(
            """
            # name: a
            type Query {
              me: User
              orderById(id: ID!): Order @lookup @internal
            }

            type User @key(fields: "id") {
              id: ID!
              orders: [Order!]!
            }

            type Order @key(fields: "id") {
              id: ID!
            }
            """,
            """
            # name: b
            type Query {
              userById(id: ID!): User @lookup @internal
            }

            type User @key(fields: "id") {
              id: ID!
              name: String
              currency: String
              tier: String
            }
            """,
            """
            # name: c
            type Query {
              orderById(id: ID!): Order @lookup @internal
              userById(id: ID!): User @lookup @internal
            }

            type User @key(fields: "id") @context(name: "user") {
              id: ID!
              discount(tier: String @require(field: "tier")): Int
            }

            type Order @key(fields: "id") {
              id: ID!
              amount(currency: String @require(field: "$user.currency")): Int
            }
            """);

    private static FusionSchemaDefinition CreateNodeSchema()
        => ComposeSchema(
            """
            # name: b
            interface Node {
              id: ID!
            }

            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            type Item implements Node @key(fields: "id") {
              id: ID!
              ownerName: String
              stock: String
            }
            """,
            """
            # name: c
            interface Node {
              id: ID!
            }

            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            type Item implements Node @key(fields: "id") {
              id: ID!
              title: String
              label(name: String @require(field: "ownerName")): String
            }
            """);
}
