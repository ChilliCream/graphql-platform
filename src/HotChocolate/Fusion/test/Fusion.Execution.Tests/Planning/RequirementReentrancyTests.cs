using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Types;

namespace HotChocolate.Fusion.Planning;

public sealed class RequirementReentrancyTests : FusionTestBase
{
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
            id: 801e1a5952dbc3ded1d1ebffa965e7dae98a2207163f3780571706f687de7486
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
            expandedNodes: 9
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
              - id: 3
                type: Operation
                schema: RECOMMENDATION
                operation:
                  name: getProducts_123456789101112_3
                  kind: Query
                  document: |
                    query getProducts_123456789101112_3(
                      $__fusion_2_category: ProductCategory!
                      $__fusion_3_id: ID!
                    ) {
                      productById(id: $__fusion_3_id) {
                        recommendations(category: $__fusion_2_category) {
                          product {
                            id
                          }
                        }
                      }
                    }
                  hash: 62ab5f2bd924ee611762bc87cb4e7d5bb7a82c9282f7905bf42988a6e4df9a87
                  shortHash: 62ab5f2b
                  xxHash: 18051846084359952735
                lookupTypeName: Product
                resultSelectionSet: >-
                  { recommendations }
                source: $.productById
                target: $.products
                requirements:
                  - name: __fusion_2_category
                    type: ProductCategory!
                    path: $.products
                    selectionMap: >-
                      category
                  - name: __fusion_3_id
                    type: ID!
                    path: $.products
                    selectionMap: >-
                      id
                dependencies:
                  - id: 1
              - id: 4
                type: Operation
                schema: CATALOG
                operation:
                  name: getProducts_123456789101112_4
                  kind: Query
                  document: |
                    query getProducts_123456789101112_4($__fusion_4_id: ID!) {
                      productById(id: $__fusion_4_id) {
                        category
                      }
                    }
                  hash: c3ec317c58bcd489d4ee6de43815202ed15c85b21524d97a5ae8886801738962
                  shortHash: c3ec317c
                  xxHash: 3278968804357444885
                lookupTypeName: Product
                resultSelectionSet: >-
                  { category }
                source: $.productById
                target: $.products.recommendations.product
                requirements:
                  - name: __fusion_4_id
                    type: ID!
                    path: $.products.recommendations.product
                    selectionMap: >-
                      id
                dependencies:
                  - id: 3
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
            id: 121a97d180604bdae65b2f707caabda1f1080b8cb8f83abf41027cb9d320763e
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
            expandedNodes: 9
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
              - id: 3
                type: Operation
                schema: RATINGS
                operation:
                  name: GetSupplier_123456789101112_3
                  kind: Query
                  document: |
                    query GetSupplier_123456789101112_3(
                      $__fusion_2_isEligibleForHighlyRecommended: Boolean!
                      $__fusion_3_dbId: Int!
                    ) {
                      supplierByDbId(dbId: $__fusion_3_dbId) {
                        rating(
                          isEligibleForHighlyRecommended: $__fusion_2_isEligibleForHighlyRecommended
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
                  hash: 84cc4f4a377f7cc53e96b87eae6852c20acce611e74f96a390fca767593ebca6
                  shortHash: 84cc4f4a
                  xxHash: 9528180627630970477
                lookupTypeName: Supplier
                resultSelectionSet: >-
                  { rating }
                source: $.supplierByDbId
                target: $.supplierBySlug<Supplier>
                requirements:
                  - name: __fusion_2_isEligibleForHighlyRecommended
                    type: Boolean!
                    path: $.supplierBySlug<Supplier>
                    selectionMap: >-
                      _isEligibleForHighlyRecommended
                  - name: __fusion_3_dbId
                    type: Int!
                    path: $.supplierBySlug<Supplier>
                    selectionMap: >-
                      dbId
                dependencies:
                  - id: 1
              - id: 4
                type: Operation
                schema: BOOKINGS
                operation:
                  name: GetSupplier_123456789101112_4
                  kind: Query
                  document: |
                    query GetSupplier_123456789101112_4($__fusion_4_dbId: Int!) {
                      bookingByDbId(dbId: $__fusion_4_dbId) {
                        customer {
                          firstName
                        }
                      }
                    }
                  hash: ffd8c2a9c35df97f4e4324cc6ea4ac55475467f85173000a9459925356a6bf18
                  shortHash: ffd8c2a9
                  xxHash: 17488616570353774644
                lookupTypeName: Booking
                resultSelectionSet: >-
                  { customer }
                source: $.bookingByDbId
                target: $.supplierBySlug<Supplier>.rating.reviews.edges.node.booking
                requirements:
                  - name: __fusion_4_dbId
                    type: Int!
                    path: $.supplierBySlug<Supplier>.rating.reviews.edges.node.booking
                    selectionMap: >-
                      dbId
                dependencies:
                  - id: 3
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

    [Fact]
    public void Plan_Should_ResolveSharedObjectField_When_SubFieldLivesInAnotherSchemaBelowNode()
    {
        // arrange
        var schema = ComposeSchema(
            options => options.Merger.EnableGlobalObjectIdentification = true,
            """
            # name: accounts
            interface Node {
              id: ID!
            }

            type Query {
              node(id: ID!): Node @lookup @shareable
              accountById(id: ID!): Account @lookup
            }

            type Account implements Node @key(fields: "id") {
              id: ID!
              tier: String!
              settings: AccountSettings! @shareable
            }

            type AccountSettings {
              canRename: Boolean!
            }
            """,
            """
            # name: billing
            type Query {
              accountById(id: ID!): Account @lookup @internal
            }

            type Account @key(fields: "id") {
              id: ID!
              settings: AccountSettings! @shareable
            }

            type AccountSettings {
              canManageBilling: Boolean!
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              node(id: "x") {
                ... on Account {
                  settings {
                    canManageBilling
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ResolveSharedObjectFieldWithRequire_When_SubFieldLivesInAnotherSchemaBelowNode()
    {
        // arrange
        var schema = ComposeSchema(
            options => options.Merger.EnableGlobalObjectIdentification = true,
            """
            # name: accounts
            interface Node {
              id: ID!
            }

            type Query {
              node(id: ID!): Node @lookup @shareable
              accountById(id: ID!): Account @lookup
            }

            type Account implements Node @key(fields: "id") {
              id: ID!
              tier: String!
              settings: AccountSettings! @shareable
            }

            type AccountSettings {
              canRename: Boolean!
            }
            """,
            """
            # name: billing
            type Query {
              accountById(id: ID!): Account @lookup @internal
            }

            type Account @key(fields: "id") {
              id: ID!
              settings(tier: String! @require(field: "tier")): AccountSettings! @shareable
            }

            type AccountSettings {
              canManageBilling: Boolean!
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              node(id: "x") {
                ... on Account {
                  settings {
                    canManageBilling
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ContinueSameNodeBranchAcrossMultipleSchemas_When_SharedObjectFieldSplitsAcrossThreeSchemas()
    {
        // arrange
        var schema = ComposeSchema(
            options => options.Merger.EnableGlobalObjectIdentification = true,
            """
            # name: accounts
            interface Node {
              id: ID!
            }

            type Query {
              node(id: ID!): Node @lookup @shareable
              accountById(id: ID!): Account @lookup
            }

            type Account implements Node @key(fields: "id") {
              id: ID!
              tier: String!
              settings: AccountSettings! @shareable
            }

            type AccountSettings {
              canRename: Boolean!
            }
            """,
            """
            # name: billing
            type Query {
              accountById(id: ID!): Account @lookup @internal
            }

            type Account @key(fields: "id") {
              id: ID!
              settings: AccountSettings! @shareable
            }

            type AccountSettings {
              canManageBilling: Boolean!
            }
            """,
            """
            # name: audit
            type Query {
              accountById(id: ID!): Account @lookup @internal
            }

            type Account @key(fields: "id") {
              id: ID!
              settings: AccountSettings! @shareable
            }

            type AccountSettings {
              canAudit: Boolean!
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              node(id: "x") {
                ... on Account {
                  settings {
                    canManageBilling
                    canAudit
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ContinueSameNodeBranchAcrossMultipleSchemas_When_SharedFieldIsSelectedDirectlyOnNodeInterface()
    {
        // arrange
        var schema = ComposeSchema(
            options =>
            {
                options.Merger.EnableGlobalObjectIdentification = true;
                options.Merger.NodeResolution = NodeResolution.SourceSchema;
            },
            """
            # name: accounts
            interface Node {
              id: ID!
              settings: AccountSettings!
            }

            type Query {
              node(id: ID!): Node @lookup @shareable
              accountById(id: ID!): Account @lookup
            }

            type Account implements Node @key(fields: "id") {
              id: ID!
              tier: String!
              settings: AccountSettings! @shareable
            }

            type AccountSettings {
              canRename: Boolean!
            }
            """,
            """
            # name: billing
            interface Node {
              id: ID!
              settings: AccountSettings!
            }

            type Query {
              accountById(id: ID!): Account @lookup @internal
            }

            type Account implements Node @key(fields: "id") {
              id: ID!
              settings: AccountSettings! @shareable
            }

            type AccountSettings {
              canManageBilling: Boolean!
            }
            """,
            """
            # name: audit
            interface Node {
              id: ID!
              settings: AccountSettings!
            }

            type Query {
              accountById(id: ID!): Account @lookup @internal
            }

            type Account implements Node @key(fields: "id") {
              id: ID!
              settings: AccountSettings! @shareable
            }

            type AccountSettings {
              canAudit: Boolean!
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              node(id: "x") {
                settings {
                  canManageBilling
                  canAudit
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_MergeSharedObjectFieldsAcrossSchemas_When_LocalAndRemoteFieldsSelectedBelowNode()
    {
        // arrange
        var schema = ComposeSchema(
            options => options.Merger.EnableGlobalObjectIdentification = true,
            """
            # name: accounts
            interface Node {
              id: ID!
            }

            type Query {
              node(id: ID!): Node @lookup @shareable
              accountById(id: ID!): Account @lookup
            }

            type Account implements Node @key(fields: "id") {
              id: ID!
              tier: String!
              settings: AccountSettings! @shareable
            }

            type AccountSettings {
              canRename: Boolean!
            }
            """,
            """
            # name: billing
            type Query {
              accountById(id: ID!): Account @lookup @internal
            }

            type Account @key(fields: "id") {
              id: ID!
              settings(tier: String! @require(field: "tier")): AccountSettings! @shareable
            }

            type AccountSettings {
              canManageBilling: Boolean!
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              node(id: "x") {
                ... on Account {
                  settings {
                    canRename
                    canManageBilling
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ResolveContextRequirement_When_SharedObjectFieldLivesBelowNode()
    {
        // arrange
        var schema = ComposeSchema(
            options => options.Merger.EnableGlobalObjectIdentification = true,
            """
            # name: accounts
            interface Node {
              id: ID!
            }

            type Query {
              node(id: ID!): Node @lookup @shareable
              accountById(id: ID!): Account @lookup
            }

            type Account implements Node @key(fields: "id") @context(name: "account") {
              id: ID!
              tier: String!
              settings: AccountSettings! @shareable
            }

            type AccountSettings {
              canRename: Boolean!
            }
            """,
            """
            # name: billing
            type Query {
              accountById(id: ID!): Account @lookup @internal
              billingProfileById(id: ID!): BillingProfile @lookup @internal
            }

            type Account @key(fields: "id") @context(name: "account") {
              id: ID!
              settings: AccountSettings! @shareable
            }

            type AccountSettings {
              profile: BillingProfile!
            }

            type BillingProfile @key(fields: "id") {
              id: ID!
              canManageBilling(tier: String! @require(field: "$account.tier")): Boolean!
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              node(id: "x") {
                ... on Account {
                  settings {
                    canRename
                    profile {
                      canManageBilling
                    }
                  }
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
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
