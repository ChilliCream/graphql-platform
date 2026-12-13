using System.Text;
using System.Text.Json;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Execution.Errors;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Execution.Results;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning;

public class RequirementReentrancyTests : FusionTestBase
{
    [Fact]
    public void Execute_Should_ResolveCategory_When_ReenteringCatalogThroughRecommendations()
    {
        // arrange
        var schema = CreateRecommendationSchema();
        var plan = PlanOperation(schema, """
            query getProducts { products { category recommendations { product { category } } } }
            """);
        var nodes = plan.AllNodes.OfType<OperationExecutionNode>().ToArray();
        using var arena = new MemoryArena();
        using var store = CreateResultStore(arena, schema, plan);

        // act
        MergeResult(store, arena, nodes[0], CompactPath.Root,
            """{"data":{"products":[{"category":"BOOKS","id":"outer"}]}}""");
        var recommendation = Assert.Single(store.CreateVariableValueSets(nodes[1].Target, [], nodes[1].Requirements));
        MergeResult(store, arena, nodes[1], recommendation.Path,
            """{"data":{"productById":{"recommendations":[{"product":{"__typename":"Product","id":"inner"}}]}}}""");
        var catalog = Assert.Single(store.CreateVariableValueSets(nodes[2].Target, [], nodes[2].Requirements));
        using var variables = JsonDocument.Parse(catalog.Values.AsSequence());
        MergeResult(store, arena, nodes[2], catalog.Path,
            """{"data":{"productById":{"category":"ELECTRONICS"}}}""");

        // assert
        Assert.Equal(2, nodes[1].Requirements.Length);
        Assert.Equal("inner", variables.RootElement.GetProperty(nodes[2].Requirements[0].Key).GetString());
        Assert.Equal("ELECTRONICS", store.Result.Data.GetProperty("products")[0]
            .GetProperty("recommendations")[0].GetProperty("product").GetProperty("category").GetString());
    }

    [Fact]
    public void Execute_Should_ResolveCustomer_When_ReenteringBookingsThroughRating()
    {
        // arrange
        var schema = CreateSupplierRatingSchema();
        var plan = PlanOperation(schema, """
            query GetSupplier {
              supplierBySlug(slug: "some-slug") {
                ... on Supplier {
                  rating { reviews(first: 20) { edges { node { booking { customer { firstName } } } } } }
                }
              }
            }
            """);
        var nodes = plan.AllNodes.OfType<OperationExecutionNode>().ToArray();
        using var arena = new MemoryArena();
        using var store = CreateResultStore(arena, schema, plan);

        // act
        MergeResult(store, arena, nodes[0], CompactPath.Root,
            """{"data":{"supplierBySlug":{"__typename":"Supplier","dbId":1,"_isEligibleForHighlyRecommended":true}}}""");
        var rating = Assert.Single(store.CreateVariableValueSets(nodes[1].Target, [], nodes[1].Requirements));
        MergeResult(store, arena, nodes[1], rating.Path, """
            {"data":{"supplierByDbId":{"rating":{"reviews":{"edges":[{"node":{"booking":{"__typename":"Booking","dbId":42}}}]}}}}}
            """);
        var booking = Assert.Single(store.CreateVariableValueSets(nodes[2].Target, [], nodes[2].Requirements));
        using var variables = JsonDocument.Parse(booking.Values.AsSequence());
        MergeResult(store, arena, nodes[2], booking.Path,
            """{"data":{"bookingByDbId":{"customer":{"firstName":"Ada"}}}}""");

        // assert
        Assert.Equal(2, nodes[1].Requirements.Length);
        Assert.Equal(42, variables.RootElement.GetProperty(nodes[2].Requirements[0].Key).GetInt32());
        Assert.Equal("Ada", store.Result.Data.GetProperty("supplierBySlug").GetProperty("rating")
            .GetProperty("reviews").GetProperty("edges")[0].GetProperty("node").GetProperty("booking")
            .GetProperty("customer").GetProperty("firstName").GetString());
    }

    private static FetchResultStore CreateResultStore(
        MemoryArena arena,
        FusionSchemaDefinition schema,
        OperationPlan plan)
    {
        var store = new FetchResultStore();
        store.Initialize(arena, schema, DefaultErrorHandler.Default, plan.Operation,
            ErrorHandlingMode.Propagate, includeFlags: default, deferFlags: default, pathSegmentLocalPoolCapacity: 16);
        return store;
    }

    private static void MergeResult(
        FetchResultStore store,
        MemoryArena arena,
        OperationExecutionNode node,
        CompactPath path,
        string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        var document = SourceResultDocument.Parse(arena, bytes, bytes.Length);
        var added = store.AddPartialResult(
            node.Source, new SourceSchemaResult(path, document), node.ResultSelectionSet, containsErrors: false);
        Assert.True(added);
    }

    [Fact]
    public void Plan_Should_Reenter_Catalog_When_InnerProductCategory_Crosses_RequireBoundary()
    {
        // arrange
        var schema = CreateRecommendationSchema();

        // act
        // products (catalog) -> recommendations (recommendation service, @require "category")
        //   -> product.category (must re-enter the catalog service)
        var plan = PlanOperation(
            schema,
            """
            query getProducts {
              products {
                category
                recommendations {
                  product {
                    category
                  }
                }
              }
            }
            """);

        // assert
        // the recommendation service does not own Product.category, so its operation must
        // select only the inner product key (id) and a separate re-entrant catalog lookup
        // resolves product.category (target $.products.recommendations.product).
        MatchInline(
            plan,
            """
            id: 62beb13401aeef5b650b299d0d226f12fdcb0fd639c4d70ed45376fc17c0e4ae
            operation:
              - document: |
                  query getProducts {
                    products {
                      category
                      category @fusion__requirement
                      recommendations {
                        product {
                          category
                          id @fusion__requirement
                        }
                      }
                      id @fusion__requirement
                    }
                  }
                name: getProducts
                kind: Query
                id: "123456789101112"
                hash: "123456789101112"
                shortHash: "123456789101112"
            searchSpace: 3
            expandedNodes: 13
            nodes:
              - id: 1
                type: Operation
                schema: CATALOG
                operation:
                  name: getProducts_123456789101112_1
                  kind: Query
                  document: |
                    query getProducts_123456789101112_1 {
                      products {
                        category
                        id
                      }
                    }
                  hash: c2403114f6f09c86c97a9e83c0e8fe59a99c21c3d7dabecb2fd78f5ccf696b49
                  shortHash: c2403114
                  xxHash: 268309587490145033
                resultSelectionSet: >-
                  { products }
              - id: 2
                type: Operation
                schema: RECOMMENDATION
                operation:
                  name: getProducts_123456789101112_2
                  kind: Query
                  document: |
                    query getProducts_123456789101112_2(
                      $__fusion_1_id: ID!
                      $__fusion_2_category: ProductCategory!
                      $__fusion_5_category: ProductCategory!
                    ) {
                      productById(id: $__fusion_1_id) {
                        recommendations(category: $__fusion_2_category) {
                          product {
                            __typename
                          }
                        }
                        fusion__requirement_recommendations_0: recommendations(
                          category: $__fusion_5_category
                        ) {
                          product {
                            id
                          }
                        }
                      }
                    }
                  hash: ebab249d6f768b490cd63864c7656e053b6cbb2394d23600815314bbb645f92d
                  shortHash: ebab249d
                  xxHash: 1991344015210619485
                lookupTypeName: Product
                resultSelectionSet: >-
                  { recommendations fusion__requirement_recommendations_0 }
                source: $.productById
                target: $.products
                requirements:
                  - name: __fusion_1_id
                    type: ID!
                    path: $.products
                    selectionMap: >-
                      id
                  - name: __fusion_2_category
                    type: ProductCategory!
                    path: $.products
                    selectionMap: >-
                      category
                  - name: __fusion_5_category
                    type: ProductCategory!
                    path: $.products
                    selectionMap: >-
                      category
                dependencies:
                  - id: 1
              - id: 3
                type: Operation
                schema: CATALOG
                operation:
                  name: getProducts_123456789101112_3
                  kind: Query
                  document: |
                    query getProducts_123456789101112_3($__fusion_3_id: ID!) {
                      productById(id: $__fusion_3_id) {
                        category
                      }
                    }
                  hash: 5acfa42f4d14d14363b32844b7ec13a24e483282c6e4e4b7183f8af990018d65
                  shortHash: 5acfa42f
                  xxHash: 8386566027887711454
                lookupTypeName: Product
                resultSelectionSet: >-
                  { category }
                source: $.productById
                target: $.products.recommendations.product
                requirements:
                  - name: __fusion_3_id
                    type: ID!
                    path: $.products.recommendations.product
                    selectionMap: >-
                      id
                dependencies:
                  - id: 2
            """);
    }

    [Fact]
    public void Plan_Should_StayInRecommendation_When_InnerProduct_Selects_OnlyId()
    {
        // arrange
        var schema = CreateRecommendationSchema();

        // act
        // control: inner selection is `id`, already owned by the recommendation service,
        // so no re-entrant lookup back into the catalog is required.
        var plan = PlanOperation(
            schema,
            """
            query getProducts {
              products {
                category
                recommendations {
                  product {
                    id
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_Reenter_Catalog_When_EnteringFromRecommendation_Standalone()
    {
        // arrange
        var schema = CreateRecommendationSchema();

        // act
        // control: enter from the recommendation service directly (no outer @require
        // boundary), product.category still needs a re-entrant lookup into the catalog.
        var plan = PlanOperation(
            schema,
            """
            query getProducts {
              recommendations {
                product {
                  category
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_Resolve_User_When_Node_Entry_Crosses_Required_Field()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: PRODUCTS
            schema {
              query: Query
            }

            interface Node {
              id: ID!
            }

            type Query {
              node(id: ID!): Node @lookup @shareable
              productById(id: Int! @is(field: "productId")): Product @lookup @internal
            }

            type Product implements Node @key(fields: "productId") {
              productId: Int!
              id: ID!
              reviewAudience: String!
            }
            """,
            """
            # name: REVIEWS
            schema {
              query: Query
            }

            interface Node {
              id: ID!
            }

            type Query {
              node(id: ID!): Node @lookup @shareable
              productById(id: Int! @is(field: "productId")): Product @lookup @internal
            }

            type Product @key(fields: "productId") {
              productId: Int!
              reviews(
                audience: String! @require(field: "reviewAudience"))
                : [Review!]
            }

            type Review implements Node {
              id: ID!
              author: User
            }

            type User @key(fields: "userId") {
              userId: ID!
            }
            """,
            """
            # name: USERS
            schema {
              query: Query
            }

            type Query {
              userById(id: ID! @is(field: "userId"))
                : User @lookup @internal
            }

            type User @key(fields: "userId") {
              userId: ID!
              name: String
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            query GetProduct($id: ID!) {
              node(id: $id) {
                ... on Product {
                  reviews {
                    author {
                      name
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
    public void Plan_Should_Resolve_User_When_Node_ConcreteFragment_IsConditional()
    {
        // arrange
        var schema = CreateRequiredFieldSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query GetProduct($id: ID!, $include: Boolean!) {
              node(id: $id) {
                ... on Product @include(if: $include) {
                  reviews {
                    author {
                      name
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
    public void Plan_Should_Resolve_User_When_Union_Entry_Crosses_Required_Field()
    {
        // arrange
        var schema = CreateRequiredFieldSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query SearchProduct {
              searchProduct {
                ... on ProductSearchResult {
                  product {
                    reviews {
                      author {
                        name
                      }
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
    public void Plan_Should_Inline_Separate_LookupRequirements_When_Targeting_Same_NodeBranch()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: PRODUCTS
            schema {
              query: Query
            }

            interface Node {
              id: ID!
            }

            type Query {
              node(id: ID!): Node @lookup @shareable
              productById(id: Int! @is(field: "productId")): Product @lookup @internal
            }

            type Product implements Node @key(fields: "productId") {
              productId: Int!
              id: ID!
              reviewAudience: String!
              recommendationAudience: String!
            }
            """,
            """
            # name: REVIEWS
            schema {
              query: Query
            }

            type Query {
              productById(id: Int! @is(field: "productId")): Product @lookup @internal
            }

            type Product @key(fields: "productId") {
              productId: Int!
              reviews(
                audience: String! @require(field: "reviewAudience"))
                : [Review!]
            }

            type Review {
              body: String
            }
            """,
            """
            # name: RECOMMENDATIONS
            schema {
              query: Query
            }

            type Query {
              productById(id: Int! @is(field: "productId")): Product @lookup @internal
            }

            type Product @key(fields: "productId") {
              productId: Int!
              recommendations(
                audience: String! @require(field: "recommendationAudience"))
                : [Recommendation!]
            }

            type Recommendation {
              text: String
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            query GetProduct($id: ID!) {
              node(id: $id) {
                ... on Product {
                  reviews {
                    body
                  }
                  recommendations {
                    text
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_Keep_Require_Subtree_In_Owning_Schema_When_Entry_Schema_Declares_Nested_Lookup()
    {
        // arrange
        var schema = CreateSupplierRatingSchema();

        // act
        // supplierBySlug (suppliers) -> rating (ratings, @require "_isEligibleForHighlyRecommended")
        //   -> review.booking.customer (must hop into the bookings service). The suppliers
        //   service also declares a Booking lookup, but owns neither Supplier.rating nor
        //   Booking.customer.
        var plan = PlanOperation(
            schema,
            """
            query GetSupplier {
              supplierBySlug(slug: "some-slug") {
                ... on Supplier {
                  rating {
                    reviews(first: 20) {
                      edges {
                        node {
                          booking {
                            customer {
                              firstName
                            }
                          }
                        }
                      }
                    }
                  }
                }
              }
            }
            """);

        // assert
        // the suppliers service must only resolve the entry field, the entity key and the
        // required field, the whole rating subtree belongs to the ratings service.
        MatchInline(
            plan,
            """
            id: ca3a6f73945610dd384fe7322dfc176d89c0b765cf9af079ea84525100a77e10
            operation:
              - document: |
                  query GetSupplier {
                    supplierBySlug(slug: "some-slug") {
                      __typename @fusion__requirement
                      ... on Supplier {
                        rating {
                          reviews(first: 20) {
                            edges {
                              node {
                                booking {
                                  customer {
                                    firstName
                                  }
                                  dbId @fusion__requirement
                                }
                              }
                            }
                          }
                        }
                        dbId @fusion__requirement
                        _isEligibleForHighlyRecommended @fusion__requirement
                      }
                    }
                  }
                name: GetSupplier
                kind: Query
                id: "123456789101112"
                hash: "123456789101112"
                shortHash: "123456789101112"
            searchSpace: 3
            expandedNodes: 13
            nodes:
              - id: 1
                type: Operation
                schema: SUPPLIERS
                operation:
                  name: GetSupplier_123456789101112_1
                  kind: Query
                  document: |
                    query GetSupplier_123456789101112_1 {
                      supplierBySlug(slug: "some-slug") {
                        __typename
                        ... on Supplier {
                          dbId
                          _isEligibleForHighlyRecommended
                        }
                      }
                    }
                  hash: 3d7ab9b2b684c0d872a12dc4b733607576b499c701863a10b993ae40769ba30d
                  shortHash: 3d7ab9b2
                  xxHash: 2968827130586625208
                resultSelectionSet: >-
                  { supplierBySlug }
              - id: 2
                type: Operation
                schema: RATINGS
                operation:
                  name: GetSupplier_123456789101112_2
                  kind: Query
                  document: |
                    query GetSupplier_123456789101112_2(
                      $__fusion_1_dbId: Int!
                      $__fusion_2_isEligibleForHighlyRecommended: Boolean!
                      $__fusion_5_isEligibleForHighlyRecommended: Boolean!
                    ) {
                      supplierByDbId(dbId: $__fusion_1_dbId) {
                        rating(
                          isEligibleForHighlyRecommended: $__fusion_2_isEligibleForHighlyRecommended
                        ) {
                          reviews(first: 20) {
                            edges {
                              node {
                                booking {
                                  __typename
                                }
                              }
                            }
                          }
                        }
                        fusion__requirement_rating_0: rating(
                          isEligibleForHighlyRecommended: $__fusion_5_isEligibleForHighlyRecommended
                        ) {
                          reviews(first: 20) {
                            edges {
                              node {
                                booking {
                                  dbId
                                }
                              }
                            }
                          }
                        }
                      }
                    }
                  hash: 0c0f72396ecd920a9c9dacadd6e245767cc3cecccf2c7ce75602472df49ec386
                  shortHash: 0c0f7239
                  xxHash: 8913525019133613492
                lookupTypeName: Supplier
                resultSelectionSet: >-
                  { rating fusion__requirement_rating_0 }
                source: $.supplierByDbId
                target: $.supplierBySlug<Supplier>
                requirements:
                  - name: __fusion_1_dbId
                    type: Int!
                    path: $.supplierBySlug<Supplier>
                    selectionMap: >-
                      dbId
                  - name: __fusion_2_isEligibleForHighlyRecommended
                    type: Boolean!
                    path: $.supplierBySlug<Supplier>
                    selectionMap: >-
                      _isEligibleForHighlyRecommended
                  - name: __fusion_5_isEligibleForHighlyRecommended
                    type: Boolean!
                    path: $.supplierBySlug<Supplier>
                    selectionMap: >-
                      _isEligibleForHighlyRecommended
                dependencies:
                  - id: 1
              - id: 3
                type: Operation
                schema: BOOKINGS
                operation:
                  name: GetSupplier_123456789101112_3
                  kind: Query
                  document: |
                    query GetSupplier_123456789101112_3($__fusion_3_dbId: Int!) {
                      bookingByDbId(dbId: $__fusion_3_dbId) {
                        customer {
                          firstName
                        }
                      }
                    }
                  hash: 6c29e70c070602f63029592bdb6d1f154a9bc8c5add46e17faab77bd172ea2f8
                  shortHash: 6c29e70c
                  xxHash: 7495537339014907364
                lookupTypeName: Booking
                resultSelectionSet: >-
                  { customer }
                source: $.bookingByDbId
                target: $.supplierBySlug<Supplier>.rating.reviews.edges.node.booking
                requirements:
                  - name: __fusion_3_dbId
                    type: Int!
                    path: $.supplierBySlug<Supplier>.rating.reviews.edges.node.booking
                    selectionMap: >-
                      dbId
                dependencies:
                  - id: 2
            """);
    }

    [Fact]
    public void Plan_Should_TakeRequirementLookupKeyFromNodeBranch_When_OnlyRequiringSchemaOwnsKey()
    {
        // arrange
        var schema = CreateNodeBranchKeySchema(NodeResolution.Gateway);

        // act
        var snapshot = PlanNodeBranchKeyOperations(schema, "Q2hhdDox");

        // assert
        snapshot.MatchMarkdownSnapshot();
    }

    [Fact]
    public void Plan_Should_TakeRequirementLookupKeyFromNodeBranch_When_SourceSchemaResolvesNode()
    {
        // arrange
        var schema = CreateNodeBranchKeySchema(NodeResolution.SourceSchema);

        // act
        var snapshot = PlanNodeBranchKeyOperations(schema, "c1");

        // assert
        snapshot.MatchMarkdownSnapshot();
    }

    private static Snapshot PlanNodeBranchKeyOperations(FusionSchemaDefinition schema, string id)
    {
        (string Name, string Operation)[] operations =
        [
            ("requiring-field",
                $$"""
                query RequiringField {
                  node(id: "{{id}}") {
                    ... on Chat {
                      summary
                    }
                  }
                }
                """),
            ("key-and-requiring-field",
                $$"""
                query KeyAndRequiringField {
                  node(id: "{{id}}") {
                    ... on Chat {
                      id
                      summary
                    }
                  }
                }
                """),
            ("field-and-requiring-field",
                $$"""
                query FieldAndRequiringField {
                  node(id: "{{id}}") {
                    ... on Chat {
                      title
                      summary
                    }
                  }
                }
                """)
        ];

        var formatter = new YamlOperationPlanFormatter();
        var snapshot = Snapshot.Create();

        foreach (var (name, operation) in operations)
        {
            snapshot.Add(formatter.Format(PlanOperation(schema, operation)), name, MarkdownLanguages.Yaml);
        }

        return snapshot;
    }

    private static FusionSchemaDefinition CreateNodeBranchKeySchema(NodeResolution nodeResolution)
        => ComposeSchema(
            options =>
            {
                options.Merger.EnableGlobalObjectIdentification = true;
                options.Merger.NodeResolution = nodeResolution;
            },
            """
            # name: a
            type Query {
              node(id: ID!): Node @lookup @shareable
            }

            interface Node {
              id: ID!
            }

            type Chat implements Node @key(fields: "id") {
              id: ID!
              title: String
              summary(text: String @require(field: "text")): String
            }
            """,
            """
            # name: b
            type Query {
              chatById(id: ID!): Chat @lookup @internal
            }

            type Chat @key(fields: "id") {
              id: ID! @external
              text: String!
            }
            """);

    private static FusionSchemaDefinition CreateRequiredFieldSchema()
        => ComposeSchema(
            """
            # name: PRODUCTS
            schema {
              query: Query
            }

            interface Node {
              id: ID!
            }

            type Query {
              node(id: ID!): Node @lookup @shareable
              searchProduct: SearchResult
              productById(id: Int! @is(field: "productId")): Product @lookup @internal
            }

            union SearchResult = ProductSearchResult

            type ProductSearchResult {
              product: Product!
            }

            type Product implements Node @key(fields: "productId") {
              productId: Int!
              id: ID!
              reviewAudience: String!
            }
            """,
            """
            # name: REVIEWS
            schema {
              query: Query
            }

            interface Node {
              id: ID!
            }

            type Query {
              node(id: ID!): Node @lookup @shareable
              productById(id: Int! @is(field: "productId")): Product @lookup @internal
            }

            type Product @key(fields: "productId") {
              productId: Int!
              reviews(
                audience: String! @require(field: "reviewAudience"))
                : [Review!]
            }

            type Review implements Node {
              id: ID!
              author: User
            }

            type User @key(fields: "userId") {
              userId: ID!
            }
            """,
            """
            # name: USERS
            schema {
              query: Query
            }

            type Query {
              userById(id: ID! @is(field: "userId"))
                : User @lookup @internal
            }

            type User @key(fields: "userId") {
              userId: ID!
              name: String
            }
            """);

    private static FusionSchemaDefinition CreateRecommendationSchema()
    {
        return ComposeSchema(
            """
            # name: CATALOG
            schema {
              query: Query
            }

            type Query {
              products: [Product!]
              productById(id: ID! @is(field: "id")): Product @lookup
            }

            type Product @key(fields: "id") {
              id: ID!
              category: ProductCategory!
            }

            enum ProductCategory {
              ELECTRONICS
              BOOKS
            }
            """,
            """
            # name: RECOMMENDATION
            schema {
              query: Query
            }

            type Query {
              recommendations: [Recommendation!]
              productById(id: ID! @is(field: "id")): Product @lookup @internal
            }

            type Product @key(fields: "id") {
              id: ID!
              recommendations(
                category: ProductCategory! @require(field: "category")): [Recommendation!]
            }

            type Recommendation @key(fields: "id") {
              id: ID!
              product: Product
            }

            enum ProductCategory {
              ELECTRONICS
              BOOKS
            }
            """);
    }

    private static FusionSchemaDefinition CreateSupplierRatingSchema()
        => ComposeSchema(
            """
            # name: SUPPLIERS
            schema {
              query: Query
            }

            type Query {
              supplierBySlug(slug: String!): SupplierResult!
              supplierByDbId(dbId: Int! @is(field: "dbId")): Supplier @lookup @internal
              bookingByDbId(dbId: Int! @is(field: "dbId")): Booking @lookup @internal
            }

            union SupplierResult = Supplier | SupplierNotFound

            type SupplierNotFound {
              message: String!
            }

            type Supplier @key(fields: "dbId") {
              dbId: Int!
              name: String!
              _isEligibleForHighlyRecommended: Boolean!
            }

            type Booking @key(fields: "dbId") {
              dbId: Int!
            }
            """,
            """
            # name: RATINGS
            schema {
              query: Query
            }

            type Query {
              supplierByDbId(dbId: Int! @is(field: "dbId")): Supplier @lookup @internal
            }

            type Supplier @key(fields: "dbId") {
              dbId: Int!
              rating(
                isEligibleForHighlyRecommended: Boolean!
                  @require(field: "_isEligibleForHighlyRecommended")): Rating!
            }

            type Rating {
              average: Float!
              reviews(first: Int): ReviewConnection
            }

            type ReviewConnection {
              edges: [ReviewEdge!]
            }

            type ReviewEdge {
              node: Review!
            }

            type Review {
              booking: Booking
            }

            type Booking @key(fields: "dbId") {
              dbId: Int!
            }
            """,
            """
            # name: BOOKINGS
            schema {
              query: Query
            }

            type Query {
              bookingByDbId(dbId: Int! @is(field: "dbId")): Booking @lookup @internal
            }

            type Booking @key(fields: "dbId") {
              dbId: Int!
              customer: Customer
            }

            type Customer {
              firstName: String
            }
            """);
}
