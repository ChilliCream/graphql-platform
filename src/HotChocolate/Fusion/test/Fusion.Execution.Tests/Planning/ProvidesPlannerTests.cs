using HotChocolate.Fusion.Types;

namespace HotChocolate.Fusion.Planning;

public sealed class ProvidesPlannerTests : FusionTestBase
{
    [Fact]
    public void Provides_Partial_Covers_Some()
    {
        // arrange
        var schema = CreatePartialProvidesSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              products {
                reviews {
                  author {
                    username
                    email
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Provides_On_Interface()
    {
        // arrange
        var schema = CreateProvidesOnInterfaceSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              book {
                featured {
                  ... on Cat {
                    age
                  }
                  ... on Dog {
                    tricks
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void PlanOperation_Should_CoverOnlyMatchingUnionMember_When_ProvidesIsTypeConditioned()
    {
        // arrange
        var schema = CreateProvidesOnUnionSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              media {
                ... on Book {
                  id
                  title
                }
                ... on Movie {
                  id
                  title
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Provides_External_Without_Cover()
    {
        // arrange
        var schema = CreatePartialProvidesSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              products {
                reviews {
                  author {
                    email
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Provides_Deeply_Nested_Chain()
    {
        // arrange
        var schema = CreateDeeplyNestedProvidesSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              root {
                level1 {
                  level2 {
                    level3 {
                      value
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
    public void Provides_With_Requires_Interaction()
    {
        // arrange
        var schema = CreateProvidesWithRequiresSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              orders {
                item {
                  shippingCost
                }
              }
            }
            """);

        // assert
        // op1 fetches 'weight' from 'orders' because 'Order.item' provides it, despite @external.
        MatchSnapshot(plan);
    }

    [Fact]
    public void PlanOperation_Should_ReadRequirementThroughLookup_When_EventStreamMessageLacksProvidedField()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: orders
            schema {
              query: Query
              subscription: Subscription
            }

            type Query {
              orderById(id: ID!): Order @lookup
            }

            type Subscription {
              orderChanged: Order @eventStream(message: "id item { sku }", topics: ["orderChanged"])
            }

            type Order @key(fields: "id") {
              id: ID!
              item: Item @provides(fields: "weight")
            }

            type Item @key(fields: "sku") {
              sku: String!
              weight: Int @external
            }
            """,
            """
            # name: shipping
            schema {
              query: Query
            }

            type Query {
              itemBySku(sku: String!): Item @lookup @internal
            }

            type Item @key(fields: "sku") {
              sku: String!
              shippingCost(weight: Int @require(field: "weight")): Float
            }
            """,
            """
            # name: inventory
            schema {
              query: Query
            }

            type Query {
              itemBySku(sku: String!): Item @lookup @internal
            }

            type Item @key(fields: "sku") {
              sku: String!
              weight: Int
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            subscription {
              orderChanged {
                item {
                  shippingCost
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Planner_Should_Route_To_Owning_Source_When_Local_Field_Is_Orphan_External()
    {
        // arrange
        var schema = CreateOrphanExternalSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              reviews {
                product {
                  name
                }
              }
            }
            """);

        // assert
        // The query enters the 'reviews' source (which owns Query.reviews). 'reviews'
        // also declares Product.name, but as @external with no @provides on the query
        // path referencing it. The partitioner must therefore refuse to resolve 'name'
        // from 'reviews' and route it to 'products' via a productById lookup.
        MatchSnapshot(plan);
    }

    [Fact]
    public void Provides_Shareable_Override()
    {
        // arrange
        var schema = CreateProvidesShareableOverrideSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query {
              products {
                reviews {
                  author {
                    displayName
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void PlanOperation_Should_FetchSharedRootFieldFromBothSchemas_When_ProvidedEntityLacksSelectedField()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            schema {
              query: Query
            }

            type Query {
              topOrders: [Order] @shareable @provides(fields: "customer { id }")
            }

            type Order {
              id: ID! @shareable
              customer: Customer @external
            }

            type Customer {
              id: ID! @external
              name: String
            }
            """,
            """
            # name: b
            schema {
              query: Query
            }

            type Query {
              topOrders: [Order] @shareable
            }

            type Order {
              id: ID! @shareable
              customer: Customer
            }

            type Customer {
              id: ID! @shareable
              email: String
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              topOrders {
                customer {
                  name
                  email
                }
              }
            }
            """);

        // assert
        MatchInline(
            plan,
            """
            id: 32a2bf93b9def9b9986b3da286b42c1a8a67753555849e05a4bb734ea6386576
            operation:
              - document: |
                  {
                    topOrders {
                      customer {
                        name
                        email
                      }
                    }
                  }
                kind: Query
                id: "123456789101112"
                hash: "123456789101112"
                shortHash: "123456789101112"
            searchSpace: 2
            expandedNodes: 2
            nodes:
              - id: 1
                type: Operation
                schema: a
                operation:
                  name: Op_123456789101112_1
                  kind: Query
                  document: |
                    query Op_123456789101112_1 {
                      topOrders {
                        customer {
                          name
                        }
                      }
                    }
                  hash: 07825de2f59448f4ecc6f2327a456745b9a9db678fe091db009cf7c53e1dd5a7
                  shortHash: 07825de2
                  xxHash: 12056292174082988652
                resultSelectionSet: >-
                  { topOrders { customer { name } } }
              - id: 2
                type: Operation
                schema: b
                operation:
                  name: Op_123456789101112_2
                  kind: Query
                  document: |
                    query Op_123456789101112_2 {
                      topOrders {
                        customer {
                          email
                        }
                      }
                    }
                  hash: ad2bc7b2275979f829ffcd508765484b608258454963b47c4fe109a468cf6b65
                  shortHash: ad2bc7b2
                  xxHash: 13100717385094878081
                resultSelectionSet: >-
                  { topOrders { customer { email } } }
            """);
    }

    [Fact]
    public void PlanOperation_Should_ReenterEntityForProvidedField_When_FieldBelowIsExternalInReenteredSchema()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            schema {
              query: Query
            }

            type Query {
              orderById(id: ID!): Order @lookup @internal
            }

            type Order {
              id: ID! @shareable
              item: Item @shareable @provides(fields: "customer { id }")
            }

            type Item {
              customer: Customer @external
            }

            type Customer {
              id: ID! @external
              name: String
            }
            """,
            """
            # name: b
            schema {
              query: Query
            }

            type Query {
              orders: [Order]
            }

            type Order {
              id: ID! @shareable
              item: Item @shareable
            }

            type Item {
              customer: Customer @shareable
            }

            type Customer {
              id: ID! @shareable
              email: String
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                item {
                  customer {
                    name
                    email
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void PlanOperation_Should_ReadRequirementAlongSharedPath_When_OtherSchemaSharesWholePath()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            schema {
              query: Query
            }

            type Query {
              wrapper: Wrapper @shareable
            }

            type Wrapper {
              entity: Entity @shareable
            }

            type Entity {
              id: ID @shareable
              name(age: Int @require(field: "age")): String
            }
            """,
            """
            # name: b
            schema {
              query: Query
            }

            type Query {
              wrapper: Wrapper @shareable
            }

            type Wrapper {
              entity: Entity @shareable
            }

            type Entity {
              id: ID @shareable
              age: Int
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              wrapper {
                entity {
                  name
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void PlanOperation_Should_ReadRequiredFieldWithParent_When_InterfaceHasProvidedField()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: orders
            extend schema
              @link(
                url: "https://specs.apollo.dev/federation/v2.11"
                import: ["@external", "@key", "@provides"])

            type Query {
              orders: [Order!]!
            }

            type Order {
              media: Media @provides(fields: "dimensions { weight }")
            }

            interface Media {
              sku: String!
              dimensions: Dimensions
            }

            type Book implements Media @key(fields: "sku") {
              sku: String!
              dimensions: Dimensions @external
            }

            type Film implements Media @key(fields: "sku") {
              sku: String!
              dimensions: Dimensions @external
            }

            type Dimensions {
              weight: Int @external
            }
            """,
            """
            # name: shipping
            type Query {
              bookBySku(sku: String!): Book @lookup @internal
              filmBySku(sku: String!): Film @lookup @internal
            }

            interface Media {
              shippingCost(weight: Int): Int
            }

            type Book implements Media @key(fields: "sku") {
              sku: String!
              shippingCost(weight: Int @require(field: "dimensions.weight")): Int
            }

            type Film implements Media @key(fields: "sku") {
              sku: String!
              shippingCost(weight: Int @require(field: "dimensions.weight")): Int
            }
            """,
            """
            # name: inventory
            type Query {
              bookBySku(sku: String!): Book @lookup @internal
              filmBySku(sku: String!): Film @lookup @internal
            }

            type Book @key(fields: "sku") {
              sku: String!
              dimensions: Dimensions
            }

            type Film @key(fields: "sku") {
              sku: String!
              dimensions: Dimensions
            }

            type Dimensions {
              weight: Int @shareable
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                media {
                  shippingCost
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void PlanOperation_Should_ReadProvidedFieldWithCondition_When_ConditionIsBetweenContextAndReader()
    {
        // arrange
        // part and maker are read from other schemas, so the step of makerCost has no condition.
        var schema = ComposeSchema(
            """
            # name: orders
            type Query {
              orders: [Order!]!
            }

            type Order {
              item: Item @provides(fields: "weight")
            }

            type Item @key(fields: "sku") {
              sku: String!
              weight: Int @external
            }
            """,
            """
            # name: shipping
            type Query {
              itemBySku(sku: String!): Item @lookup @internal
              makerById(id: String!): Maker @lookup @internal
            }

            type Item @key(fields: "sku") @context(name: "item") {
              sku: String!
              name: String
            }

            type Maker @key(fields: "id") {
              id: String!
              makerCost(weight: Int @require(field: "$item.weight")): Int
            }
            """,
            """
            # name: inventory
            type Query {
              itemBySku(sku: String!): Item @lookup @internal
            }

            type Item @key(fields: "sku") {
              sku: String!
              weight: Int
              part: Part
            }

            type Part @key(fields: "id") {
              id: String!
            }
            """,
            """
            # name: parts
            type Query {
              partById(id: String!): Part @lookup @internal
            }

            type Part @key(fields: "id") {
              id: String!
              maker: Maker
            }

            type Maker @key(fields: "id") {
              id: String!
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            query ($withPart: Boolean!) {
              orders {
                item {
                  name
                  part @include(if: $withPart) {
                    maker {
                      makerCost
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
    public void PlanOperation_Should_NotReadProvidedFieldWithParent_When_OtherContextRootIsNotReadable()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: orders
            type Query {
              orders: [Order!]!
            }

            type Order {
              item: Item @provides(fields: "weight")
            }

            type Item @key(fields: "sku") {
              sku: String!
              weight: Int @external
              holder: Holder @provides(fields: "... on Crate { weight }")
            }

            interface Holder {
              sku: String!
              part: Part
            }

            type Crate implements Holder @key(fields: "sku") {
              sku: String!
              weight: Int @external
              part: Part
            }

            type Bag implements Holder @key(fields: "sku") {
              sku: String!
              part: Part
            }

            type Part @key(fields: "id") {
              id: String!
            }
            """,
            """
            # name: shipping
            type Query {
              itemBySku(sku: String!): Item @lookup @internal
              crateBySku(sku: String!): Crate @lookup @internal
              partById(id: String!): Part @lookup @internal
            }

            type Item @key(fields: "sku") @context(name: "box") {
              sku: String!
              name: String
            }

            type Crate @key(fields: "sku") @context(name: "box") {
              sku: String!
              name: String
            }

            type Part @key(fields: "id") {
              id: String!
              partCost(weight: Int @require(field: "$box.weight")): Int
            }
            """,
            """
            # name: inventory
            type Query {
              itemBySku(sku: String!): Item @lookup @internal
              crateBySku(sku: String!): Crate @lookup @internal
            }

            type Item @key(fields: "sku") {
              sku: String!
              weight: Int
            }

            type Crate @key(fields: "sku") {
              sku: String!
              weight: Int
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                item {
                  sku
                  holder {
                    sku
                    part {
                      id
                      partCost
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
    public void PlanOperation_Should_ReadProvidedFieldWithParent_When_EveryContextRootIsReadable()
    {
        // arrange
        // orders provides the weight of the item and has the weight of the crate itself.
        var schema = ComposeSchema(
            """
            # name: orders
            type Query {
              orders: [Order!]!
            }

            type Order {
              item: Item @provides(fields: "weight")
            }

            type Item @key(fields: "sku") {
              sku: String!
              weight: Int @external
              holder: Holder
            }

            interface Holder {
              sku: String!
              part: Part
            }

            type Crate implements Holder @key(fields: "sku") {
              sku: String!
              weight: Int
              part: Part
            }

            type Bag implements Holder @key(fields: "sku") {
              sku: String!
              part: Part
            }

            type Part @key(fields: "id") {
              id: String!
            }
            """,
            """
            # name: shipping
            type Query {
              itemBySku(sku: String!): Item @lookup @internal
              crateBySku(sku: String!): Crate @lookup @internal
              partById(id: String!): Part @lookup @internal
            }

            type Item @key(fields: "sku") @context(name: "box") {
              sku: String!
              name: String
            }

            type Crate @key(fields: "sku") @context(name: "box") {
              sku: String!
              name: String
            }

            type Part @key(fields: "id") {
              id: String!
              partCost(weight: Int @require(field: "$box.weight")): Int
            }
            """,
            """
            # name: inventory
            type Query {
              itemBySku(sku: String!): Item @lookup @internal
            }

            type Item @key(fields: "sku") {
              sku: String!
              weight: Int
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                item {
                  sku
                  holder {
                    sku
                    part {
                      id
                      partCost
                    }
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    private static FusionSchemaDefinition CreatePartialProvidesSchema()
    {
        return ComposeSchema(
            """
            # name: products
            schema {
              query: Query
            }

            type Query {
              products: [Product]
            }

            type Product @key(fields: "upc") {
              upc: String!
              name: String
            }
            """,
            """
            # name: reviews
            schema {
              query: Query
            }

            type Query {
              productByUpc(upc: String! @is(field: "upc")): Product @lookup @internal
              userById(id: ID! @is(field: "id")): User @lookup @internal
            }

            type Product @key(fields: "upc") {
              upc: String!
              reviews: [Review]
            }

            type Review @key(fields: "id") {
              id: ID!
              author: User @provides(fields: "username")
            }

            type User @key(fields: "id") {
              id: ID!
              username: String @external
            }
            """,
            """
            # name: users
            schema {
              query: Query
            }

            type Query {
              userById(id: ID! @is(field: "id")): User @lookup @internal
            }

            type User @key(fields: "id") {
              id: ID!
              username: String
              email: String
              name: String
            }
            """);
    }

    private static FusionSchemaDefinition CreateProvidesOnInterfaceSchema()
    {
        return ComposeSchema(
            """
            # name: a
            schema {
              query: Query
            }

            type Query {
              book: Book
            }

            type Book @key(fields: "id") {
              id: ID!
              featured: Animal @provides(fields: "... on Cat { age } ... on Dog { tricks }")
            }

            interface Animal {
              id: ID!
            }

            type Cat implements Animal @key(fields: "id") {
              id: ID!
              age: Int @external
            }

            type Dog implements Animal @key(fields: "id") {
              id: ID!
              tricks: [String] @external
            }
            """,
            """
            # name: b
            schema {
              query: Query
            }

            type Query {
              catById(id: ID! @is(field: "id")): Cat @lookup @internal
              dogById(id: ID! @is(field: "id")): Dog @lookup @internal
            }

            interface Animal {
              id: ID!
            }

            type Cat implements Animal @key(fields: "id") {
              id: ID!
              age: Int
            }

            type Dog implements Animal @key(fields: "id") {
              id: ID!
              tricks: [String]
            }
            """);
    }

    private static FusionSchemaDefinition CreateProvidesOnUnionSchema()
    {
        return ComposeSchema(
            """
            # name: media
            schema {
              query: Query
            }

            type Query {
              media: [Media] @provides(fields: "... on Book { title }")
            }

            union Media = Book | Movie

            type Book @key(fields: "id") {
              id: ID!
              title: String @external
            }

            type Movie @key(fields: "id") {
              id: ID!
            }
            """,
            """
            # name: titles
            schema {
              query: Query
            }

            type Query {
              bookById(id: ID! @is(field: "id")): Book @lookup @internal
              movieById(id: ID! @is(field: "id")): Movie @lookup @internal
            }

            type Book @key(fields: "id") {
              id: ID!
              title: String
            }

            type Movie @key(fields: "id") {
              id: ID!
              title: String
            }
            """);
    }

    private static FusionSchemaDefinition CreateDeeplyNestedProvidesSchema()
    {
        return ComposeSchema(
            """
            # name: a
            schema {
              query: Query
            }

            type Query {
              root: Root
            }

            type Root {
              level1: Level1 @provides(fields: "level2 { level3 { value } }")
            }

            type Level1 @key(fields: "id") {
              id: ID!
              level2: Level2 @external
            }

            type Level2 @key(fields: "id") {
              id: ID!
              level3: Level3 @external
            }

            type Level3 @key(fields: "id") {
              id: ID!
              value: String @external
            }
            """,
            """
            # name: b
            schema {
              query: Query
            }

            type Query {
              level1ById(id: ID! @is(field: "id")): Level1 @lookup @internal
              level2ById(id: ID! @is(field: "id")): Level2 @lookup @internal
              level3ById(id: ID! @is(field: "id")): Level3 @lookup @internal
            }

            type Level1 @key(fields: "id") {
              id: ID!
              level2: Level2
            }

            type Level2 @key(fields: "id") {
              id: ID!
              level3: Level3
            }

            type Level3 @key(fields: "id") {
              id: ID!
              value: String
            }
            """);
    }

    private static FusionSchemaDefinition CreateProvidesWithRequiresSchema()
    {
        return ComposeSchema(
            """
            # name: orders
            schema {
              query: Query
            }

            type Query {
              orders: [Order]
            }

            type Order @key(fields: "id") {
              id: ID!
              item: Item @provides(fields: "weight")
            }

            type Item @key(fields: "sku") {
              sku: String!
              weight: Int @external
            }
            """,
            """
            # name: shipping
            schema {
              query: Query
            }

            type Query {
              itemBySku(sku: String! @is(field: "sku")): Item @lookup @internal
            }

            type Item @key(fields: "sku") {
              sku: String!
              shippingCost(weight: Int @require(field: "weight")): Float
            }
            """,
            """
            # name: inventory
            schema {
              query: Query
            }

            type Query {
              itemBySku(sku: String! @is(field: "sku")): Item @lookup @internal
            }

            type Item @key(fields: "sku") {
              sku: String!
              weight: Int
            }
            """);
    }

    private static FusionSchemaDefinition CreateOrphanExternalSchema()
    {
        return ComposeSchema(
            """
            # name: reviews
            schema {
              query: Query
            }

            type Query {
              reviews: [Review]
              # off-path @provides exists only to satisfy the ExternalUnusedRule;
              # it is never exercised by the query under test.
              productByName(name: String!): Product @provides(fields: "name")
            }

            type Review @key(fields: "id") {
              id: ID!
              body: String
              product: Product
            }

            type Product @key(fields: "id") {
              id: ID!
              name: String @external
            }
            """,
            """
            # name: products
            schema {
              query: Query
            }

            type Query {
              productById(id: ID! @is(field: "id")): Product @lookup @internal
            }

            type Product @key(fields: "id") {
              id: ID!
              name: String
            }
            """);
    }

    private static FusionSchemaDefinition CreateProvidesShareableOverrideSchema()
    {
        return ComposeSchema(
            """
            # name: products
            schema {
              query: Query
            }

            type Query {
              products: [Product]
            }

            type Product @key(fields: "upc") {
              upc: String!
              reviews: [Review]
            }

            type Review @key(fields: "id") {
              id: ID!
              author: User @provides(fields: "displayName")
            }

            type User @key(fields: "id") {
              id: ID!
              displayName: String @external
            }
            """,
            """
            # name: users
            schema {
              query: Query
            }

            type Query {
              userById(id: ID! @is(field: "id")): User @lookup @internal
            }

            type User @key(fields: "id") {
              id: ID!
              displayName: String @shareable
            }
            """,
            """
            # name: accounts
            schema {
              query: Query
            }

            type Query {
              userById(id: ID! @is(field: "id")): User @lookup @internal
            }

            type User @key(fields: "id") {
              id: ID!
              displayName: String @shareable
            }
            """);
    }

    [Fact]
    public void PlanOperation_Should_ReadProvidedField_When_ReaderIsBelowLookupOfParent()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: orders
            schema {
              query: Query
            }

            type Query {
              orders: [Order!]
            }

            type Order @key(fields: "id") {
              id: ID! @shareable
              item: Item @shareable @provides(fields: "weight")
            }

            type Item @key(fields: "sku") {
              sku: String! @shareable
              weight: Int @external
            }
            """,
            """
            # name: shipping
            schema {
              query: Query
            }

            type Query {
              orderById(id: ID!): Order @lookup @internal
            }

            type Order @key(fields: "id") {
              id: ID! @shareable
              item: Item @shareable
            }

            type Item {
              sku: String! @shareable
              shippingCost(weight: Int @require(field: "weight")): Float
            }
            """,
            """
            # name: inventory
            schema {
              query: Query
            }

            type Query {
              itemBySku(sku: String!): Item @lookup @internal
            }

            type Item @key(fields: "sku") {
              sku: String! @shareable
              weight: Int
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              orders {
                item {
                  shippingCost
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void PlanOperation_Should_ReadProvidedFieldWithoutCondition_When_ConditionalReaderHasNoLookup()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: orders
            schema {
              query: Query
            }

            type Query {
              orders: [Order!]
            }

            type Order @key(fields: "id") {
              id: ID! @shareable
              item: Item @shareable @provides(fields: "weight")
            }

            type Item @key(fields: "sku") {
              sku: String! @shareable
              weight: Int @external
            }
            """,
            """
            # name: shipping
            schema {
              query: Query
            }

            type Query {
              orderById(id: ID!): Order @lookup @internal
            }

            type Order @key(fields: "id") {
              id: ID! @shareable
              item: Item @shareable
            }

            type Item {
              sku: String! @shareable
              shippingCost(weight: Int @require(field: "weight")): Float
            }
            """,
            """
            # name: inventory
            schema {
              query: Query
            }

            type Query {
              itemBySku(sku: String!): Item @lookup @internal
            }

            type Item @key(fields: "sku") {
              sku: String! @shareable
              weight: Int
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            query ($withCost: Boolean!) {
              orders {
                item {
                  sku
                  shippingCost @include(if: $withCost)
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void PlanOperation_Should_ReadProvidedFieldWithCondition_When_ConditionalReaderHasLookup()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: orders
            schema {
              query: Query
            }

            type Query {
              orders: [Order!]
            }

            type Order @key(fields: "id") {
              id: ID! @shareable
              item: Item @shareable @provides(fields: "weight")
            }

            type Item @key(fields: "sku") {
              sku: String! @shareable
              weight: Int @external
            }
            """,
            """
            # name: shipping
            schema {
              query: Query
            }

            type Query {
              itemBySku(sku: String!): Item @lookup @internal
            }

            type Item @key(fields: "sku") {
              sku: String! @shareable
              shippingCost(weight: Int @require(field: "weight")): Float
            }
            """,
            """
            # name: inventory
            schema {
              query: Query
            }

            type Query {
              itemBySku(sku: String!): Item @lookup @internal
            }

            type Item @key(fields: "sku") {
              sku: String! @shareable
              weight: Int
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            query ($withCost: Boolean!) {
              orders {
                item {
                  sku
                  shippingCost @include(if: $withCost)
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void PlanOperation_Should_NotRepeatCondition_When_ParentOfProvidedFieldCarriesIt()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: orders
            schema {
              query: Query
            }

            type Query {
              orders: [Order!]
            }

            type Order @key(fields: "id") {
              id: ID! @shareable
              item: Item @shareable @provides(fields: "weight")
            }

            type Item @key(fields: "sku") {
              sku: String! @shareable
              weight: Int @external
            }
            """,
            """
            # name: shipping
            schema {
              query: Query
            }

            type Query {
              itemBySku(sku: String!): Item @lookup @internal
            }

            type Item @key(fields: "sku") {
              sku: String! @shareable
              shippingCost(weight: Int @require(field: "weight")): Float
            }
            """,
            """
            # name: inventory
            schema {
              query: Query
            }

            type Query {
              itemBySku(sku: String!): Item @lookup @internal
            }

            type Item @key(fields: "sku") {
              sku: String! @shareable
              weight: Int
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            query ($withCost: Boolean!) {
              orders {
                item @include(if: $withCost) {
                  sku
                  shippingCost @include(if: $withCost)
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void PlanOperation_Should_Fail_When_ReaderOfProvidedFieldIsNotBelowLookup()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: orders
            schema {
              query: Query
            }

            type Query {
              orders: [Order!] @shareable
            }

            type Order {
              note: String
              item: Item @shareable @provides(fields: "weight")
            }

            type Item @key(fields: "sku") {
              sku: String! @shareable
              weight: Int @external
            }
            """,
            """
            # name: shipping
            schema {
              query: Query
            }

            type Query {
              orders: [Order!] @shareable
            }

            type Order {
              item: Item @shareable
            }

            type Item {
              sku: String! @shareable
              shippingCost(weight: Int @require(field: "weight")): Float
            }
            """,
            """
            # name: inventory
            schema {
              query: Query
            }

            type Query {
              itemBySku(sku: String!): Item @lookup @internal
            }

            type Item @key(fields: "sku") {
              sku: String! @shareable
              weight: Int
            }
            """);

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => PlanOperation(schema, "{ orders { item { shippingCost } } }"));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    [Fact]
    public void PlanOperation_Should_Fail_When_ListIsBetweenLookupAndReaderOfProvidedField()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: orders
            schema {
              query: Query
            }

            type Query {
              orders: [Order!]
            }

            type Order @key(fields: "id") {
              id: ID! @shareable
              items: [Item!] @shareable @provides(fields: "weight")
            }

            type Item @key(fields: "sku") {
              sku: String! @shareable
              weight: Int @external
            }
            """,
            """
            # name: shipping
            schema {
              query: Query
            }

            type Query {
              orderById(id: ID!): Order @lookup @internal
            }

            type Order @key(fields: "id") {
              id: ID! @shareable
              items: [Item!] @shareable
            }

            type Item {
              sku: String! @shareable
              shippingCost(weight: Int @require(field: "weight")): Float
            }
            """,
            """
            # name: inventory
            schema {
              query: Query
            }

            type Query {
              itemBySku(sku: String!): Item @lookup @internal
            }

            type Item @key(fields: "sku") {
              sku: String! @shareable
              weight: Int
            }
            """);

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => PlanOperation(schema, "{ orders { items { shippingCost } } }"));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }
}
