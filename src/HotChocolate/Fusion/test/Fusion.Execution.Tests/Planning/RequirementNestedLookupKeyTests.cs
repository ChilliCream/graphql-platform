using HotChocolate.Fusion.Types;

namespace HotChocolate.Fusion.Planning;

public sealed class RequirementNestedLookupKeyTests : FusionTestBase
{
    [Fact]
    public void Plan_Should_ReadNestedLookupKeyInRootFetch_When_QueryHasNoParentLookup()
    {
        // arrange
        var schema = CreateSchema(withItemLookup: false);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                ownerLabel
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadNestedLookupKeyInRootFetch_When_QueryHasParentLookup()
    {
        // arrange
        var schema = CreateSchema(withItemLookup: true);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                ownerLabel
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadNestedLookupKeyInRootFetch_When_MutationHasNoParentLookup()
    {
        // arrange
        var schema = CreateSchema(withItemLookup: false);

        // act
        var plan = PlanOperation(
            schema,
            """
            mutation {
              createItem {
                ownerLabel
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadNestedLookupKeyInRootFetch_When_MutationHasParentLookup()
    {
        // arrange
        var schema = CreateSchema(withItemLookup: true);

        // act
        var plan = PlanOperation(
            schema,
            """
            mutation {
              createItem {
                ownerLabel
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadNestedLookupKeyInRootFetch_When_SubscriptionHasNoParentLookup()
    {
        // arrange
        var schema = CreateSchema(withItemLookup: false);

        // act
        var plan = PlanOperation(
            schema,
            """
            subscription {
              itemCreated {
                ownerLabel
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadNestedLookupKeyInRootFetch_When_SubscriptionHasParentLookup()
    {
        // arrange
        var schema = CreateSchema(withItemLookup: true);

        // act
        var plan = PlanOperation(
            schema,
            """
            subscription {
              itemCreated {
                ownerLabel
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadNestedLookupKeyInRootFetch_When_TwoRequirementsNeedSameLookup()
    {
        // arrange
        var schema = CreateSchema(withItemLookup: true);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                id
                ownerLabel
                ownerId
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadKeyInObjectTypeFragment_When_RequirementInterfaceDoesNotDeclareKey()
    {
        // arrange
        var schema = CreateInterfaceWithoutKeySchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                id
                price
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadKeyInObjectTypeFragment_When_SelectedInterfaceDoesNotDeclareKey()
    {
        // arrange
        var schema = CreateInterfaceWithoutKeySchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                customer {
                  discount
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadCompositeKeyInObjectTypeFragment_When_InterfaceDeclaresOnlyPartOfKey()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query {
              orderById(id: ID!): Order @lookup @internal
            }

            type Order {
              id: ID! @shareable
              price(discount: Int @require(field: "customer.discount")): Int
            }
            """,
            """
            # name: b
            type Query {
              orders: [Order]
            }

            interface Person {
              id: ID!
              name: String
            }

            type Order {
              id: ID! @shareable
              customer: Person
            }

            type Customer implements Person {
              id: ID! @shareable
              kind: String! @shareable
              name: String @shareable
            }
            """,
            """
            # name: c
            type Query {
              customerByKey(id: ID!, kind: String!): Customer @lookup @internal
            }

            interface Person {
              discount: Int
            }

            type Customer implements Person @key(fields: "id kind") {
              id: ID! @shareable
              kind: String! @shareable
              name: String @shareable
              discount: Int
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                id
                price
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadEachKeyInObjectTypeFragment_When_TwoTypesNeedKeyNotDeclaredOnInterface()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query {
              orderById(id: ID!): Order @lookup @internal
            }

            type Order {
              id: ID! @shareable
              price(discount: Int @require(field: "customer.discount")): Int
            }
            """,
            """
            # name: b
            type Query {
              orders: [Order]
            }

            interface Person {
              name: String
            }

            type Order {
              id: ID! @shareable
              customer: Person
            }

            type Customer implements Person {
              id: ID! @shareable
              name: String @shareable
            }

            type Employee implements Person {
              id: ID! @shareable
              name: String @shareable
            }
            """,
            """
            # name: c
            type Query {
              customerById(id: ID!): Customer @lookup @internal
              employeeById(id: ID!): Employee @lookup @internal
            }

            interface Person {
              discount: Int
            }

            type Customer implements Person {
              id: ID! @shareable
              name: String @shareable
              discount: Int
            }

            type Employee implements Person {
              id: ID! @shareable
              name: String @shareable
              discount: Int
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                id
                price
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadKeyInObjectTypeFragment_When_RequirementParentIsReachedThroughInternalLookup()
    {
        // arrange
        var schema = CreateLookupParentSchema(InternalOrderLookup);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                id
                status
                price
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadKeyInObjectTypeFragment_When_MutationRequirementParentIsReachedThroughInternalLookup()
    {
        // arrange
        var schema = CreateLookupParentSchema(InternalOrderLookup);

        // act
        var plan = PlanOperation(
            schema,
            """
            mutation {
              createOrder {
                status
                price
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadKeyInObjectTypeFragment_When_SelectedInterfaceParentIsReachedThroughInternalLookup()
    {
        // arrange
        var schema = CreateLookupParentSchema(InternalOrderLookup);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                status
                customer {
                  discount
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadKeyInObjectTypeFragment_When_MutationRequirementInterfaceDoesNotDeclareKey()
    {
        // arrange
        var schema = CreateInterfaceWithoutKeySchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            mutation {
              createOrder {
                id
                price
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadKeyInObjectTypeFragment_When_RequirementParentIsReachedThroughPublicLookup()
    {
        // arrange
        var schema = CreateLookupParentSchema(PublicOrderLookup);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                id
                status
                price
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadKeyInObjectTypeFragment_When_MutationRequirementParentIsReachedThroughPublicLookup()
    {
        // arrange
        var schema = CreateLookupParentSchema(PublicOrderLookup);

        // act
        var plan = PlanOperation(
            schema,
            """
            mutation {
              createOrder {
                status
                price
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadKeyInObjectTypeFragment_When_SelectedInterfaceParentIsReachedThroughPublicLookup()
    {
        // arrange
        var schema = CreateLookupParentSchema(PublicOrderLookup);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                status
                customer {
                  discount
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadKeyInObjectTypeFragment_When_RequirementParentIsReachedThroughNestedLookup()
    {
        // arrange
        var schema = CreateLookupParentSchema(NestedOrderLookup);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                id
                status
                price
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadKeyInObjectTypeFragment_When_MutationRequirementParentIsReachedThroughNestedLookup()
    {
        // arrange
        var schema = CreateLookupParentSchema(NestedOrderLookup);

        // act
        var plan = PlanOperation(
            schema,
            """
            mutation {
              createOrder {
                status
                price
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadKeyInObjectTypeFragment_When_SelectedInterfaceParentIsReachedThroughNestedLookup()
    {
        // arrange
        var schema = CreateLookupParentSchema(NestedOrderLookup);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                status
                customer {
                  discount
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReadNestedLookupKeyInRequirementSelection_When_SelectedMediaHasInclude()
    {
        // arrange
        var schema = CreateSchema(withItemLookup: false);

        // act
        var plan = PlanOperation(
            schema,
            """
            query($x: Boolean!) {
              items {
                id
                ownerLabel
                media @include(if: $x) {
                  id
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    private const string PublicOrderLookup =
        """
        type Query {
          orderById(id: ID!): Order @lookup
        }
        """;

    private const string InternalOrderLookup =
        """
        type Query {
          orderById(id: ID!): Order @lookup @internal
        }
        """;

    private const string NestedOrderLookup =
        """
        type Query {
          lookups: InternalLookups! @internal
        }

        type InternalLookups @internal {
          orderById(id: ID!): Order @lookup
        }
        """;

    private static FusionSchemaDefinition CreateLookupParentSchema(string orderLookup)
        => ComposeSchema(
            """
            # name: a
            type Query {
              orderById(id: ID!): Order @lookup @internal
            }

            type Order {
              id: ID! @shareable
              price(discount: Int @require(field: "customer.discount")): Int
            }
            """,
            $$"""
            # name: b
            {{orderLookup}}

            interface Person {
              name: String
            }

            type Order @key(fields: "id") {
              id: ID! @shareable
              status: String
              customer: Person
            }

            type Customer implements Person {
              id: ID! @shareable
              name: String @shareable
            }
            """,
            """
            # name: c
            type Query {
              customerById(id: ID!): Customer @lookup @internal
            }

            interface Person {
              discount: Int
            }

            type Customer implements Person {
              id: ID! @shareable
              name: String @shareable
              discount: Int
            }
            """,
            """
            # name: d
            type Query {
              orders: [Order]
            }

            type Mutation {
              createOrder: Order
            }

            type Order @key(fields: "id") {
              id: ID! @shareable
            }
            """);

    private static FusionSchemaDefinition CreateInterfaceWithoutKeySchema()
        => ComposeSchema(
            """
            # name: a
            type Query {
              orderById(id: ID!): Order @lookup @internal
            }

            type Order {
              id: ID! @shareable
              price(discount: Int @require(field: "customer.discount")): Int
            }
            """,
            """
            # name: b
            type Query {
              orders: [Order]
            }

            type Mutation {
              createOrder: Order
            }

            interface Person {
              name: String
            }

            type Order {
              id: ID! @shareable
              customer: Person
            }

            type Customer implements Person {
              id: ID! @shareable
              name: String @shareable
            }
            """,
            """
            # name: c
            type Query {
              customerById(id: ID!): Customer @lookup @internal
            }

            interface Person {
              discount: Int
            }

            type Customer implements Person {
              id: ID! @shareable
              name: String @shareable
              discount: Int
            }
            """);

    private static FusionSchemaDefinition CreateSchema(bool withItemLookup)
        => ComposeSchema(
            """
            # name: b
            type Query {
              photoById(id: String!): Photo @lookup
              ownerById(id: String!): Owner @lookup
            }

            type Photo @key(fields: "id") {
              id: String!
              owner: Owner
            }

            type Owner @key(fields: "id") {
              id: String!
              name: String @shareable
            }
            """,
            $$"""
            # name: c
            type Query {
              items: [Item!]!
              {{(withItemLookup ? "itemById(id: String!): Item @lookup @internal" : string.Empty)}}
            }

            type Mutation {
              createItem: Item!
            }

            type Subscription {
              itemCreated: Item!
            }

            type Item @key(fields: "id") {
              id: String!
              media: Media
            }

            interface Media {
              id: String!
              owner: Owner
            }

            type Photo implements Media @key(fields: "id") {
              id: String!
              owner: Owner @external
            }

            type Video implements Media {
              id: String!
              owner: Owner
            }

            type Owner @key(fields: "id") {
              id: String!
              name: String @shareable
            }
            """,
            """
            # name: r
            type Query {
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              media: Media @external
              ownerLabel(name: String @require(field: "media<Photo>.owner.name")): String
              ownerId(id: String @require(field: "media<Photo>.owner.id")): String
            }

            interface Media {
              owner: Owner
            }

            type Photo implements Media {
              owner: Owner @external
            }

            type Owner {
              id: String! @external
              name: String @external
            }
            """);
}
