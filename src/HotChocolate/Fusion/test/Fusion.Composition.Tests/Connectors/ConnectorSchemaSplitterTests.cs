using System.Collections.Immutable;
using HotChocolate.Features;
using HotChocolate.Fusion.ApolloFederation;
using HotChocolate.Fusion.Comparers;
using HotChocolate.Fusion.Logging;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Connectors;

public sealed class ConnectorSchemaSplitterTests
{
    [Fact]
    public void Split_Should_CreateOneSchemaPerConnector_When_SchemaHasConnectors()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                    query: Query
                }

                type Query {
                    userById(id: ID!): User
                        @lookup
                        @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
                }

                type User {
                    id: ID!
                    name: String
                    orders(userId: ID! @require(field: "id")): [Order]
                        @http(
                            source: "crm"
                            route: "/users/{$args.userId}/orders"
                            selection: "items[{ id total: amount.value }]"
                        )
                }

                type Order {
                    id: ID!
                    total: Float
                }
                """));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        result.Value.Select(Print).MatchInlineSnapshots(
        [
            """
            # crm_Query_userById_0

            type Query {
              userById(id: ID!): User
                @lookup
                @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type User @key(fields: "id") {
              id: ID! @shareable
              name: String
            }
            """,
            """
            # crm_User_orders_0

            type Order {
              id: ID!
              total: Float
            }

            type Query {
              fusion__lookup_userById(id: ID! @is(field: "id")): User @internal @lookup
            }

            type User @key(fields: "id") {
              id: ID! @shareable
              orders: [Order]
                @http(
                  source: "crm"
                  route: "/users/{$args.userId}/orders"
                  selection: "items[{ id total: amount.value }]"
                )
            }
            """
        ]);
    }

    [Fact]
    public void Split_Should_ProvideFields_When_ListFieldUsesRootList()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                type Query {
                    users: [User!]! @http(route: "https://crm.example.com/users", selection: "[{ id name }]")
                }

                type User {
                    id: ID!
                    name: String
                    email: String
                }
                """));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        var schema = Assert.Single(result.Value);
        Assert.Equal("[User!]!", schema.QueryType!.Fields["users"].Type.ToString());
        var user = Assert.IsType<MutableObjectTypeDefinition>(schema.Types["User"]);
        Assert.Equal(["id", "name"], user.Fields.AsEnumerable().Select(f => f.Name));
    }

    [Fact]
    public void Split_Should_RecordKindAndOrigin_When_FieldHasRepeatedConnectors()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "catalog",
                // lang=graphql
                """
                type Query {
                    productById(id: ID!): Product
                        @lookup
                        @http(route: "/products/{$args.id}", selection: "{ id name }")
                        @http(route: "/legacy/products/{$args.id}", selection: "{ id }")
                    version: String @map(selection: "version")
                }

                type Product {
                    id: ID!
                    name: String
                }
                """));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        result.Value
            .Select(s =>
            {
                var origin = s.Features.GetRequired<ConnectorOriginMetadata>();
                return $"{s.Name}: {s.Features.Get<ConnectorKindMetadata>()?.Kind} "
                    + $"{origin.SchemaName} {origin.TypeName}.{origin.FieldName} {origin.Index}";
            })
            .MatchInlineSnapshots(
            [
                "catalog_Query_productById_0: Http catalog Query.productById 0",
                "catalog_Query_productById_1: Http catalog Query.productById 1",
                "catalog_Query_version_0: Map catalog Query.version 0"
            ]);
    }

    [Fact]
    public void Split_Should_MarkFieldShareable_When_SeveralConnectorsProvideIt()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "catalog",
                // lang=graphql
                """
                type Query {
                    productById(id: ID!): Product
                        @lookup
                        @http(route: "/products/{$args.id}", selection: "{ id name }")
                        @http(route: "/legacy/products/{$args.id}", selection: "{ id }")
                }

                type Product {
                    id: ID!
                    name: String
                }
                """));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        result.Value.Select(Print).MatchInlineSnapshots(
        [
            """
            # catalog_Query_productById_0

            type Product @key(fields: "id") {
              id: ID! @shareable
              name: String
            }

            type Query {
              productById(id: ID!): Product
                @lookup
                @http(route: "/products/{$args.id}", selection: "{ id name }")
                @shareable
            }
            """,
            """
            # catalog_Query_productById_1

            type Product @key(fields: "id") {
              id: ID! @shareable
            }

            type Query {
              productById(id: ID!): Product
                @lookup
                @http(route: "/legacy/products/{$args.id}", selection: "{ id }")
                @shareable
            }
            """
        ]);
    }

    [Fact]
    public void Split_Should_KeepSchema_When_SchemaHasNoConnectors()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "products",
                // lang=graphql
                """
                type Query {
                    a: String
                }
                """));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        Assert.Same(Assert.Single(schemas), Assert.Single(result.Value));
    }

    [Fact]
    public void Split_Should_KeyLookupByLookupArguments_When_ConnectorRequiresNothing()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                type Query {
                    userByEmail(address: String! @is(field: "email")): User
                        @lookup
                        @http(route: "/users?email={$args.address}", selection: "{ email }")
                }

                type User {
                    email: String!
                    avatar: String @http(route: "/avatar", selection: "url")
                }
                """));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        Print(result.Value.Single(s => s.Name == "crm_User_avatar_0")).MatchInlineSnapshot(
            """
            # crm_User_avatar_0

            type Query {
              fusion__lookup_userByEmail(email: String! @is(field: "email")): User
                @internal
                @lookup
            }

            type User @key(fields: "email") {
              email: String! @shareable
              avatar: String @http(route: "/avatar", selection: "url")
            }
            """);
    }

    [Fact]
    public void Split_Should_Compose_When_ConnectorRequiresNothing()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            type Query {
                userByEmail(address: String! @is(field: "email")): User
                    @lookup
                    @http(route: "https://api.example.com/users?email={$args.address}", selection: "{ email }")
            }

            type User {
                email: String!
                avatar: String @http(route: "https://api.example.com/avatar", selection: "url")
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Split_Should_Compose_When_FieldHasRepeatedConnectors()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "catalog",
            // lang=graphql
            """
            type Query {
                productById(id: ID!): Product
                    @lookup
                    @http(route: "https://api.example.com/products/{$args.id}", selection: "{ id name }")
                    @http(route: "https://api.example.com/legacy/products/{$args.id}", selection: "{ id }")
            }

            type Product {
                id: ID!
                name: String
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Split_Should_Compose_When_FieldRequiresFieldOfSiblingConnector()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type User {
                id: ID!
                name: String
                orders(userId: ID! @require(field: "id")): [Order]
                    @http(
                        source: "crm"
                        route: "/users/{$args.userId}/orders"
                        selection: "items[{ id total: amount.value }]"
                    )
            }

            type Order {
                id: ID!
                total: Float
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        result.Value.ToString().MatchInlineSnapshot(
            """
            schema
              @fusion__http_source(
                schema: "crm"
                name: "crm"
                baseUrl: "https://crm.example.com"
              ) {
              query: Query
            }

            type Query
              @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
              @fusion__type(schema: CRM_USER_ORDERS_0) {
              userById(id: ID! @fusion__inputField(schema: CRM_QUERY_USER_BY_ID_0)): User
                @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
                @fusion__http(
                  schema: CRM_QUERY_USER_BY_ID_0
                  source: "crm"
                  method: "GET"
                  route: "/users/{$args.id}"
                  selection: "{ id name }"
                )
            }

            type Order @fusion__type(schema: CRM_USER_ORDERS_0) {
              id: ID! @fusion__field(schema: CRM_USER_ORDERS_0)
              total: Float @fusion__field(schema: CRM_USER_ORDERS_0)
            }

            type User
              @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
              @fusion__type(schema: CRM_USER_ORDERS_0)
              @fusion__lookup(
                schema: CRM_QUERY_USER_BY_ID_0
                key: "id"
                field: "userById(id: ID!): User"
                map: ["id"]
                path: null
                internal: false
              )
              @fusion__lookup(
                schema: CRM_USER_ORDERS_0
                key: "id"
                field: "fusion__lookup_userById(id: ID!): User"
                map: ["id"]
                path: null
                internal: true
              ) {
              id: ID!
                @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
                @fusion__field(schema: CRM_USER_ORDERS_0)
              name: String @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
              orders: [Order]
                @fusion__field(schema: CRM_USER_ORDERS_0)
                @fusion__http(
                  schema: CRM_USER_ORDERS_0
                  source: "crm"
                  method: "GET"
                  route: "/users/{$args.userId}/orders"
                  selection: "items[{ id total: amount.value }]"
                  requirements: [{ argument: "userId", map: "id" }]
                )
            }
            """);
    }

    [Fact]
    public void Split_Should_FailSatisfiability_When_ConnectorsRequireEachOther()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id }")
            }

            type User {
                id: ID!
                a(b: String @require(field: "b")): String
                    @http(source: "crm", route: "/a/{$args.b}", selection: "value")
                b(a: String @require(field: "a")): String
                    @http(source: "crm", route: "/b/{$args.a}", selection: "value")
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(result.IsFailure);
        log.Select(e => $"{e.Code}: {e.Message}").MatchInlineSnapshots(
        [
            """
            UNSATISFIABLE_QUERY_PATH: Unable to access the field 'User.a' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
              Unable to transition between schemas 'CRM_QUERY_USER_BY_ID_0' and 'CRM_USER_A_0' for access to field 'CRM_USER_A_0:User.a<String>'.
                Unable to satisfy the requirement '{ b }' for lookup 'fusion__lookup_userByB' in schema 'CRM_USER_A_0'.
                  Unable to satisfy the requirement 'b'.
                    Unable to access the required field 'User.b' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
                      Unable to transition between schemas 'CRM_QUERY_USER_BY_ID_0' and 'CRM_USER_B_0' for access to required field 'CRM_USER_B_0:User.b<String>'.
                        Unable to satisfy the requirement '{ a }' for lookup 'fusion__lookup_userByA' in schema 'CRM_USER_B_0'.
                          Unable to satisfy the requirement 'a'.
                            Unable to access the required field 'User.a' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
                              Unable to transition between schemas 'CRM_QUERY_USER_BY_ID_0' and 'CRM_USER_A_0' for access to required field 'CRM_USER_A_0:User.a<String>'.
                                Unable to satisfy the requirement '{ b }' for lookup 'fusion__lookup_userByB' in schema 'CRM_USER_A_0'.
                                  Unable to satisfy the requirement 'b'.
                                    Unable to access the required field 'User.b' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
                                      Cycle detected in requirement: 'CRM_USER_B_0:User.b<String> -> CRM_USER_A_0:User.a<String> -> CRM_USER_B_0:User.b<String>'.
              Unable to transition between schemas 'CRM_QUERY_USER_BY_ID_0' and 'CRM_USER_B_0' for access to field 'CRM_USER_B_0:User.a<String>'.
                Unable to satisfy the requirement '{ a }' for lookup 'fusion__lookup_userByA' in schema 'CRM_USER_B_0'.
                  Unable to satisfy the requirement 'a'.
                    Unable to access the required field 'User.a' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
                      Unable to transition between schemas 'CRM_QUERY_USER_BY_ID_0' and 'CRM_USER_A_0' for access to required field 'CRM_USER_A_0:User.a<String>'.
                        Unable to satisfy the requirement '{ b }' for lookup 'fusion__lookup_userByB' in schema 'CRM_USER_A_0'.
                          Unable to satisfy the requirement 'b'.
                            Unable to access the required field 'User.b' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
                              Unable to transition between schemas 'CRM_QUERY_USER_BY_ID_0' and 'CRM_USER_B_0' for access to required field 'CRM_USER_B_0:User.b<String>'.
                                Unable to satisfy the requirement '{ a }' for lookup 'fusion__lookup_userByA' in schema 'CRM_USER_B_0'.
                                  Unable to satisfy the requirement 'a'.
                                    Unable to access the required field 'User.a' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
                                      Cycle detected in requirement: 'CRM_USER_A_0:User.a<String> -> CRM_USER_B_0:User.b<String> -> CRM_USER_A_0:User.a<String>'.
            """,
            """
            UNSATISFIABLE_QUERY_PATH: Unable to access the field 'User.b' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
              Unable to transition between schemas 'CRM_QUERY_USER_BY_ID_0' and 'CRM_USER_A_0' for access to field 'CRM_USER_A_0:User.b<String>'.
                Unable to satisfy the requirement '{ b }' for lookup 'fusion__lookup_userByB' in schema 'CRM_USER_A_0'.
                  Unable to satisfy the requirement 'b'.
                    Unable to access the required field 'User.b' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
                      Unable to transition between schemas 'CRM_QUERY_USER_BY_ID_0' and 'CRM_USER_B_0' for access to required field 'CRM_USER_B_0:User.b<String>'.
                        Unable to satisfy the requirement '{ a }' for lookup 'fusion__lookup_userByA' in schema 'CRM_USER_B_0'.
                          Unable to satisfy the requirement 'a'.
                            Unable to access the required field 'User.a' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
                              Unable to transition between schemas 'CRM_QUERY_USER_BY_ID_0' and 'CRM_USER_A_0' for access to required field 'CRM_USER_A_0:User.a<String>'.
                                Unable to satisfy the requirement '{ b }' for lookup 'fusion__lookup_userByB' in schema 'CRM_USER_A_0'.
                                  Unable to satisfy the requirement 'b'.
                                    Unable to access the required field 'User.b' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
                                      Cycle detected in requirement: 'CRM_USER_B_0:User.b<String> -> CRM_USER_A_0:User.a<String> -> CRM_USER_B_0:User.b<String>'.
              Unable to transition between schemas 'CRM_QUERY_USER_BY_ID_0' and 'CRM_USER_B_0' for access to field 'CRM_USER_B_0:User.b<String>'.
                Unable to satisfy the requirement '{ a }' for lookup 'fusion__lookup_userByA' in schema 'CRM_USER_B_0'.
                  Unable to satisfy the requirement 'a'.
                    Unable to access the required field 'User.a' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
                      Unable to transition between schemas 'CRM_QUERY_USER_BY_ID_0' and 'CRM_USER_A_0' for access to required field 'CRM_USER_A_0:User.a<String>'.
                        Unable to satisfy the requirement '{ b }' for lookup 'fusion__lookup_userByB' in schema 'CRM_USER_A_0'.
                          Unable to satisfy the requirement 'b'.
                            Unable to access the required field 'User.b' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
                              Unable to transition between schemas 'CRM_QUERY_USER_BY_ID_0' and 'CRM_USER_B_0' for access to required field 'CRM_USER_B_0:User.b<String>'.
                                Unable to satisfy the requirement '{ a }' for lookup 'fusion__lookup_userByA' in schema 'CRM_USER_B_0'.
                                  Unable to satisfy the requirement 'a'.
                                    Unable to access the required field 'User.a' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
                                      Cycle detected in requirement: 'CRM_USER_A_0:User.a<String> -> CRM_USER_B_0:User.b<String> -> CRM_USER_A_0:User.a<String>'.
            """
        ]);
    }

    [Fact]
    public void Split_Should_Compose_When_RequirementComesFromThirdConnector()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type User {
                id: ID!
                name: String
                accountId(userId: ID! @require(field: "id")): ID
                    @http(source: "crm", route: "/users/{$args.userId}/account", selection: "id")
                orders(accountId: ID! @require(field: "accountId")): [Order]
                    @http(
                        source: "crm"
                        route: "/accounts/{$args.accountId}/orders"
                        selection: "items[{ id }]"
                    )
            }

            type Order {
                id: ID!
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        result.Value.ToString().MatchInlineSnapshot(
            """
            schema
              @fusion__http_source(
                schema: "crm"
                name: "crm"
                baseUrl: "https://crm.example.com"
              ) {
              query: Query
            }

            type Query
              @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
              @fusion__type(schema: CRM_USER_ACCOUNT_ID_0)
              @fusion__type(schema: CRM_USER_ORDERS_0) {
              userById(id: ID! @fusion__inputField(schema: CRM_QUERY_USER_BY_ID_0)): User
                @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
                @fusion__http(
                  schema: CRM_QUERY_USER_BY_ID_0
                  source: "crm"
                  method: "GET"
                  route: "/users/{$args.id}"
                  selection: "{ id name }"
                )
            }

            type Order @fusion__type(schema: CRM_USER_ORDERS_0) {
              id: ID! @fusion__field(schema: CRM_USER_ORDERS_0)
            }

            type User
              @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
              @fusion__type(schema: CRM_USER_ACCOUNT_ID_0)
              @fusion__type(schema: CRM_USER_ORDERS_0)
              @fusion__lookup(
                schema: CRM_QUERY_USER_BY_ID_0
                key: "id"
                field: "userById(id: ID!): User"
                map: ["id"]
                path: null
                internal: false
              )
              @fusion__lookup(
                schema: CRM_USER_ACCOUNT_ID_0
                key: "id"
                field: "fusion__lookup_userById(id: ID!): User"
                map: ["id"]
                path: null
                internal: true
              )
              @fusion__lookup(
                schema: CRM_USER_ORDERS_0
                key: "accountId"
                field: "fusion__lookup_userByAccountId(accountId: ID): User"
                map: ["accountId"]
                path: null
                internal: true
              ) {
              accountId: ID
                @fusion__field(schema: CRM_USER_ACCOUNT_ID_0)
                @fusion__field(schema: CRM_USER_ORDERS_0)
                @fusion__http(
                  schema: CRM_USER_ACCOUNT_ID_0
                  source: "crm"
                  method: "GET"
                  route: "/users/{$args.userId}/account"
                  selection: "id"
                  requirements: [{ argument: "userId", map: "id" }]
                )
              id: ID!
                @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
                @fusion__field(schema: CRM_USER_ACCOUNT_ID_0)
              name: String @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
              orders: [Order]
                @fusion__field(schema: CRM_USER_ORDERS_0)
                @fusion__http(
                  schema: CRM_USER_ORDERS_0
                  source: "crm"
                  method: "GET"
                  route: "/accounts/{$args.accountId}/orders"
                  selection: "items[{ id }]"
                  requirements: [{ argument: "accountId", map: "accountId" }]
                )
            }
            """);
    }

    [Fact]
    public void Split_Should_Compose_When_FieldReturnsParentType()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type User {
                id: ID!
                name: String
                friends(id: ID! @require(field: "id")): [User]
                    @http(
                        source: "crm"
                        route: "/users/{$args.id}/friends"
                        selection: "items[{ id name }]"
                    )
            }
            """);

        // act
        var splitResult = ConnectorSchemaSplitter.Split(
            ParseAndPreprocess(sourceSchemaText),
            new CompositionLog());
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        Print(splitResult.Value.Single(s => s.Name == "crm_User_friends_0")).MatchInlineSnapshot(
            """
            # crm_User_friends_0

            type Query {
              fusion__lookup_userById(id: ID! @is(field: "id")): User @internal @lookup
            }

            type User @key(fields: "id") {
              id: ID! @shareable
              name: String @external
              friends: [User]
                @http(
                  source: "crm"
                  route: "/users/{$args.id}/friends"
                  selection: "items[{ id name }]"
                )
                @provides(fields: "name")
            }
            """);
    }

    [Fact]
    public void Split_Should_Compose_When_ParentTypeIsNestedInSelection()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type User {
                id: ID!
                name: String
                orders(userId: ID! @require(field: "id")): [Order]
                    @http(
                        source: "crm"
                        route: "/users/{$args.userId}/orders"
                        selection: "items[{ id customer: { name } }]"
                    )
            }

            type Order {
                id: ID!
                customer: User
            }
            """);

        // act
        var splitResult = ConnectorSchemaSplitter.Split(
            ParseAndPreprocess(sourceSchemaText),
            new CompositionLog());
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        Print(splitResult.Value.Single(s => s.Name == "crm_User_orders_0")).MatchInlineSnapshot(
            """
            # crm_User_orders_0

            type Order {
              id: ID!
              customer: User
            }

            type Query {
              fusion__lookup_userById(id: ID! @is(field: "id")): User @internal @lookup
            }

            type User @key(fields: "id") {
              id: ID! @shareable
              name: String @external
              orders: [Order]
                @http(
                  source: "crm"
                  route: "/users/{$args.userId}/orders"
                  selection: "items[{ id customer: { name } }]"
                )
                @provides(fields: "customer { name }")
            }
            """);
    }

    [Fact]
    public void Split_Should_Compose_When_ConnectorSitsUnderGroupingField()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
                user: UserQueries @map(selection: "{}")
            }

            type UserQueries {
                byEmail(email: String!): User
                    @http(
                        source: "crm"
                        route: "/users?email={$args.email}"
                        selection: "{ id name }"
                    )
                count: Int
                    @http(source: "crm", route: "/users/count", selection: "total")
            }

            type User {
                id: ID!
                name: String
            }
            """);

        // act
        var splitResult = ConnectorSchemaSplitter.Split(
            ParseAndPreprocess(sourceSchemaText),
            new CompositionLog());
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        splitResult.Value.Select(Print).MatchInlineSnapshots(
        [
            """
            # crm_Query_userById_0

            type Query {
              userById(id: ID!): User
                @lookup
                @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type User @key(fields: "id") {
              id: ID! @shareable
              name: String @shareable
            }
            """,
            """
            # crm_UserQueries_byEmail_0

            type Query {
              user: UserQueries @shareable
            }

            type User @key(fields: "id") {
              id: ID! @shareable
              name: String @shareable
            }

            type UserQueries {
              byEmail(email: String!): User
                @http(
                  source: "crm"
                  route: "/users?email={$args.email}"
                  selection: "{ id name }"
                )
            }
            """,
            """
            # crm_UserQueries_count_0

            type Query {
              user: UserQueries @shareable
            }

            type UserQueries {
              count: Int @http(source: "crm", route: "/users/count", selection: "total")
            }
            """
        ]);
    }

    [Fact]
    public void Split_Should_Compose_When_ConnectorsSitBelowHttpMutationField()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
                mutation: Mutation
            }

            type Query {
                ping: Int @http(source: "crm", route: "/ping", selection: "value")
            }

            type Mutation {
                user: UserMutations
                    @http(source: "crm", method: POST, route: "/user", selection: "{ id }")
            }

            type UserMutations {
                id: ID!
                rename(id: ID! @require(field: "id"), name: String!): User
                    @http(
                        source: "crm"
                        method: PATCH
                        route: "/users/{$args.id}"
                        body: "{ name: $args.name }"
                        selection: "{ id name }"
                    )
                delete(id: ID! @require(field: "id")): Boolean
                    @http(
                        source: "crm"
                        method: DELETE
                        route: "/users/{$args.id}"
                        selection: "deleted"
                    )
            }

            type User {
                id: ID!
                name: String
            }
            """);

        // act
        var splitResult = ConnectorSchemaSplitter.Split(
            ParseAndPreprocess(sourceSchemaText),
            new CompositionLog());
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        splitResult.Value.Select(Print).MatchInlineSnapshots(
        [
            """
            # crm_Mutation_user_0

            type Mutation {
              user: UserMutations
                @http(source: "crm", method: POST, route: "/user", selection: "{ id }")
            }

            type UserMutations {
              id: ID! @shareable
            }
            """,
            """
            # crm_Query_ping_0

            type Query {
              ping: Int @http(source: "crm", route: "/ping", selection: "value")
            }
            """,
            """
            # crm_UserMutations_delete_0

            type Query {
              fusion__lookup_userMutationsById(id: ID! @is(field: "id")): UserMutations
                @internal
                @lookup
            }

            type UserMutations {
              id: ID! @shareable
              delete: Boolean
                @http(
                  source: "crm"
                  method: DELETE
                  route: "/users/{$args.id}"
                  selection: "deleted"
                )
            }
            """,
            """
            # crm_UserMutations_rename_0

            type Query {
              fusion__lookup_userMutationsById(id: ID! @is(field: "id")): UserMutations
                @internal
                @lookup
            }

            type User {
              id: ID!
              name: String
            }

            type UserMutations {
              id: ID! @shareable
              rename(name: String!): User
                @http(
                  source: "crm"
                  method: PATCH
                  route: "/users/{$args.id}"
                  body: "{ name: $args.name }"
                  selection: "{ id name }"
                )
            }
            """
        ]);
    }

    [Fact]
    public void Split_Should_Compose_When_ConnectorsSitBelowRootMutationFieldResult()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
                mutation: Mutation
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type Mutation {
                createUser(name: String!): User
                    @http(
                        source: "crm"
                        method: POST
                        route: "/users"
                        body: "{ name: $args.name }"
                        selection: "{ id name }"
                    )
            }

            type User {
                id: ID!
                name: String
                stats: Stats
                    @http(source: "crm", route: "/stats", selection: "{ count }")
                orders(first: Int!): [Order]
                    @http(
                        source: "crm"
                        route: "/orders?first={$args.first}"
                        selection: "items[{ id total }]"
                    )
                invoices(userId: ID! @require(field: "id")): [Invoice]
                    @http(
                        source: "crm"
                        route: "/users/{$args.userId}/invoices"
                        selection: "items[{ id }]"
                    )
                placeOrder(userId: ID! @require(field: "id"), sku: String!): Order
                    @http(
                        source: "crm"
                        method: POST
                        route: "/users/{$args.userId}/orders"
                        body: "{ sku: $args.sku }"
                        selection: "{ id total }"
                    )
            }

            type Stats {
                count: Int
            }

            type Order {
                id: ID!
                total: Float
            }

            type Invoice {
                id: ID!
            }
            """);

        // act
        var splitResult = ConnectorSchemaSplitter.Split(
            ParseAndPreprocess(sourceSchemaText),
            new CompositionLog());
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        splitResult.Value.Select(Print).MatchInlineSnapshots(
        [
            """
            # crm_Mutation_createUser_0

            type Mutation {
              createUser(name: String!): User
                @http(
                  source: "crm"
                  method: POST
                  route: "/users"
                  body: "{ name: $args.name }"
                  selection: "{ id name }"
                )
            }

            type User @key(fields: "id") {
              id: ID! @shareable
              name: String @shareable
            }
            """,
            """
            # crm_Query_userById_0

            type Query {
              userById(id: ID!): User
                @lookup
                @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type User @key(fields: "id") {
              id: ID! @shareable
              name: String @shareable
            }
            """,
            """
            # crm_User_invoices_0

            type Invoice {
              id: ID!
            }

            type Query {
              fusion__lookup_userById(id: ID! @is(field: "id")): User @internal @lookup
            }

            type User @key(fields: "id") {
              id: ID! @shareable
              invoices: [Invoice]
                @http(
                  source: "crm"
                  route: "/users/{$args.userId}/invoices"
                  selection: "items[{ id }]"
                )
            }
            """,
            """
            # crm_User_orders_0

            type Order {
              id: ID! @shareable
              total: Float @shareable
            }

            type Query {
              fusion__lookup_userById(id: ID! @is(field: "id")): User @internal @lookup
            }

            type User @key(fields: "id") {
              id: ID! @shareable
              orders(first: Int!): [Order]
                @http(
                  source: "crm"
                  route: "/orders?first={$args.first}"
                  selection: "items[{ id total }]"
                )
            }
            """,
            """
            # crm_User_placeOrder_0

            type Order {
              id: ID! @shareable
              total: Float @shareable
            }

            type Query {
              fusion__lookup_userById(id: ID! @is(field: "id")): User @internal @lookup
            }

            type User @key(fields: "id") {
              id: ID! @shareable
              placeOrder(sku: String!): Order
                @http(
                  source: "crm"
                  method: POST
                  route: "/users/{$args.userId}/orders"
                  body: "{ sku: $args.sku }"
                  selection: "{ id total }"
                )
            }
            """,
            """
            # crm_User_stats_0

            type Query {
              fusion__lookup_userById(id: ID! @is(field: "id")): User @internal @lookup
            }

            type Stats {
              count: Int
            }

            type User @key(fields: "id") {
              id: ID! @shareable
              stats: Stats @http(source: "crm", route: "/stats", selection: "{ count }")
            }
            """
        ]);
    }

    [Fact]
    public void Compose_Should_Succeed_When_RootMutationFieldComesFromSourceSchema()
    {
        // arrange
        var connectorSchema = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type User {
                id: ID!
                stats: Stats
                    @http(source: "crm", route: "/stats", selection: "{ count }")
                orders(userId: ID! @require(field: "id")): [Order]
                    @http(
                        source: "crm"
                        route: "/users/{$args.userId}/orders"
                        selection: "items[{ id total }]"
                    )
            }

            type Stats {
                count: Int
            }

            type Order {
                id: ID!
                total: Float
            }
            """);
        var sourceSchema = new SourceSchemaText(
            "accounts",
            // lang=graphql
            """
            type Query {
                accountById(id: ID!): User @lookup
            }

            type Mutation {
                createUser(name: String!): User
            }

            type User @key(fields: "id") {
                id: ID!
                name: String
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas(
            [connectorSchema, sourceSchema]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
    }

    [Theory]
    [InlineData(
        """
        user: UserMutations @map(selection: "{}")
        """,
        LogEntryCodes.ConnectorMapOnMutationRoot,
        "Mutation.user",
        "The field 'Mutation.user' in schema 'crm' uses '@map', but a root mutation field must be "
        + "resolved by a call. Declare its fields directly on 'Mutation'.")]
    [InlineData(
        """
        user: UserMutations @http(source: "crm", method: POST, route: "/user", selection: "{}")
        """,
        LogEntryCodes.ConnectorParentKeyMissing,
        "UserMutations.rename",
        "The connector on 'UserMutations.rename' in schema 'crm' needs a key for 'UserMutations': "
        + "require a field of 'UserMutations' or declare a @lookup for it.")]
    public void Compose_Should_FailWithOneError_When_NamespaceTypeIsUnderMutation(
        string namespaceField,
        string code,
        string coordinate,
        string message)
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            $$"""
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
                mutation: Mutation
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type Mutation {
                {{namespaceField}}
            }

            type UserMutations {
                rename(id: ID!, name: String!): User
                    @http(
                        source: "crm"
                        method: PATCH
                        route: "/users/{$args.id}"
                        body: "{ name: $args.name }"
                        selection: "{ id name }"
                    )
            }

            type User {
                id: ID!
                name: String
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(code, entry.Code);
        Assert.Equal(coordinate, entry.Coordinate?.ToString());
        Assert.Equal(message, entry.Message);
    }

    [Fact]
    public void Compose_Should_Succeed_When_FieldsOfGroupingTypeAreDeclaredOnMutation()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
                mutation: Mutation
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type Mutation {
                rename(id: ID!, name: String!): User
                    @http(
                        source: "crm"
                        method: PATCH
                        route: "/users/{$args.id}"
                        body: "{ name: $args.name }"
                        selection: "{ id name }"
                    )
                delete(id: ID!): Boolean
                    @http(source: "crm", method: DELETE, route: "/users/{$args.id}", selection: "deleted")
            }

            type User {
                id: ID!
                name: String
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Compose_Should_Succeed_When_RootMutationFieldReturningEntityHasConnector()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
                mutation: Mutation
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type Mutation {
                me: User @http(source: "crm", method: POST, route: "/me", selection: "{ id name }")
            }

            type User {
                id: ID!
                name: String
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Compose_Should_Succeed_When_RootMutationFieldWithPartialConnectorTypeHasConnector()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
                mutation: Mutation
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type Mutation {
                user: UserMutations
                    @http(source: "crm", method: POST, route: "/user", selection: "{ id }")
            }

            type UserMutations {
                id: ID!
                touch(id: ID! @require(field: "id")): Int
                    @http(source: "crm", method: POST, route: "/users/{$args.id}/touch", selection: "value")
            }

            type User {
                id: ID!
                name: String
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Compose_Should_Succeed_When_RootMutationFieldWithNestedGroupingTypeHasConnector()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
                mutation: Mutation
            }

            type Query {
                ping: Int @http(source: "crm", route: "/ping", selection: "value")
            }

            type Mutation {
                user: UserMutations
                    @http(source: "crm", method: POST, route: "/user", selection: "{ id }")
            }

            type UserMutations {
                id: ID!
                orders(id: ID! @require(field: "id")): OrderMutations
                    @map(selection: "{ id: $args.id }")
            }

            type OrderMutations {
                id: ID!
                touch(id: ID! @require(field: "id")): Int
                    @http(source: "crm", method: POST, route: "/orders/{$args.id}/touch", selection: "value")
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Compose_Should_Succeed_When_ConnectorsSitBelowRootMutationFieldAsDocumented()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
                mutation: Mutation
            }

            type Query {
                ping: Int @http(source: "crm", route: "/ping", selection: "value")
            }

            type Mutation {
                createUser(name: String!): User
                    @http(source: "crm", method: POST, route: "/users", selection: "{ id name }")
            }

            type User {
                id: ID!
                name: String
                placeOrder(userId: ID! @require(field: "id"), sku: String!): Order
                    @http(source: "crm", method: POST, route: "/users/{$args.userId}/orders", selection: "{ id }")
            }

            type Order {
                id: ID!
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Compose_Should_Succeed_When_FieldWithOwnCallIsRemovedFromSelection()
    {
        // arrange
        const string providedBySelection =
            """
            extend type Query {
                last: Mutation @http(source: "crm", route: "/last", selection: "{ ping }")
            }

            type Mutation {
                ping: Int @http(source: "crm", method: POST, route: "/ping", selection: "value")
            }
            """;
        const string removedFromSelection =
            """
            extend type Query {
                last: Mutation @http(source: "crm", route: "/last", selection: "{}")
            }

            type Mutation {
                ping: Int @http(source: "crm", method: POST, route: "/ping", selection: "value")
            }
            """;

        // act
        var rejected = ComposeSingleError(providedBySelection);
        var (isSuccess, log) = ComposeCrm(removedFromSelection);

        // assert
        Assert.Equal(LogEntryCodes.ConnectorSelectionProvidesMutationField, rejected.Code);
        Assert.Equal("Query.last", rejected.Coordinate?.ToString());
        Assert.Equal(
            "The selection of the connector on 'Query.last' in schema 'crm' provides the root "
            + "mutation field 'Mutation.ping'. Remove it from the selection; a root mutation "
            + "field must be resolved by its own connector call or by a source schema.",
            rejected.Message);
        Assert.True(isSuccess);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void Compose_Should_Succeed_When_FieldWithoutCallIsRemovedFromSelectionAndGetsCall()
    {
        // arrange
        const string providedBySelection =
            """
            extend type Query {
                last: Mutation @http(source: "crm", route: "/last", selection: "{ ping }")
            }

            type Mutation {
                ping: Int
            }
            """;
        const string removedFromSelection =
            """
            extend type Query {
                last: Mutation @http(source: "crm", route: "/last", selection: "{}")
            }

            type Mutation {
                ping: Int
            }
            """;
        const string withConnector =
            """
            extend type Query {
                last: Mutation @http(source: "crm", route: "/last", selection: "{}")
            }

            type Mutation {
                ping: Int @http(source: "crm", method: POST, route: "/ping", selection: "value")
            }
            """;

        // act
        var provided = ComposeSingleError(providedBySelection);
        var notProvided = ComposeSingleError(removedFromSelection);
        var (isSuccess, log) = ComposeCrm(withConnector);

        // assert
        Assert.Equal(LogEntryCodes.ConnectorSelectionProvidesMutationField, provided.Code);
        Assert.Equal(LogEntryCodes.ConnectorFieldNotProvided, notProvided.Code);
        Assert.Equal("Mutation.ping", notProvided.Coordinate?.ToString());
        Assert.True(isSuccess);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void Compose_Should_Succeed_When_FieldFromSourceSchemaIsRemovedFromSelection()
    {
        // arrange
        const string providedBySelection =
            """
            extend type Query {
                last: Mutation @http(source: "crm", route: "/last", selection: "{ ping }")
            }

            type Mutation {
                ping: Int
                touch: Int @http(source: "crm", method: POST, route: "/touch", selection: "value")
            }
            """;
        const string removedFromSelection =
            """
            extend type Query {
                last: Mutation @http(source: "crm", route: "/last", selection: "{}")
            }

            type Mutation {
                ping: Int
                touch: Int @http(source: "crm", method: POST, route: "/touch", selection: "value")
            }
            """;
        const string removedFromSchema =
            """
            extend type Query {
                last: Mutation @http(source: "crm", route: "/last", selection: "{}")
            }

            type Mutation {
                touch: Int @http(source: "crm", method: POST, route: "/touch", selection: "value")
            }
            """;
        var accounts = CreateAccountsSchemaWithRootMutationField();

        // act
        var provided = ComposeSingleError(providedBySelection, accounts);
        var notProvided = ComposeSingleError(removedFromSelection, accounts);
        var (isSuccess, log) = ComposeCrm(removedFromSchema, accounts);

        // assert
        Assert.Equal(LogEntryCodes.ConnectorSelectionProvidesMutationField, provided.Code);
        Assert.Equal(LogEntryCodes.ConnectorFieldNotProvided, notProvided.Code);
        Assert.Equal("Mutation.ping", notProvided.Coordinate?.ToString());
        Assert.True(isSuccess);
        Assert.True(log.IsEmpty);
    }

    [Theory]
    [InlineData(
        """
        type Mutation {
            user(id: ID!): UserMutations @map(selection: "{}")
        }

        type UserMutations {
            rename(id: ID!, name: String!): User
                @http(source: "crm", method: PATCH, route: "/users/{$args.id}", selection: "{ id }")
        }
        """,
        "Mutation.user",
        "Declare its fields directly on 'Mutation'.",
        """
        type Mutation {
            rename(id: ID!, name: String!): User
                @http(source: "crm", method: PATCH, route: "/users/{$args.id}", selection: "{ id }")
        }
        """)]
    [InlineData(
        """
        type Mutation {
            users: [UserMutations] @map(selection: "[]")
        }

        type UserMutations {
            touch: Int @http(source: "crm", method: POST, route: "/touch", selection: "value")
        }
        """,
        "Mutation.users",
        "Declare its fields directly on 'Mutation'.",
        """
        type Mutation {
            touch: Int @http(source: "crm", method: POST, route: "/touch", selection: "value")
        }
        """)]
    [InlineData(
        """
        type Mutation {
            users(first: Int!): [UserMutations!]! @map(selection: "[]")
        }

        type UserMutations {
            touch: Int @http(source: "crm", method: POST, route: "/touch", selection: "value")
        }
        """,
        "Mutation.users",
        "Declare its fields directly on 'Mutation'.",
        """
        type Mutation {
            touch: Int @http(source: "crm", method: POST, route: "/touch", selection: "value")
        }
        """)]
    [InlineData(
        """
        type Mutation {
            me: User @map(selection: "{ id name }")
        }
        """,
        "Mutation.me",
        "Resolve it with a connector call or a source schema.",
        """
        type Mutation {
            me: User @http(source: "crm", method: POST, route: "/me", selection: "{ id name }")
        }
        """)]
    [InlineData(
        """
        type Mutation {
            count: Int @map(selection: "$(1)")
        }
        """,
        "Mutation.count",
        "Resolve it with a connector call or a source schema.",
        """
        type Mutation {
            count: Int @http(source: "crm", method: POST, route: "/count", selection: "value")
        }
        """)]
    [InlineData(
        """
        type Mutation {
            user: UserMutations @map(selection: "{ id: $(1) }")
        }

        type UserMutations {
            id: ID!
            touch(id: ID! @require(field: "id")): Int
                @http(source: "crm", method: POST, route: "/users/{$args.id}/touch", selection: "value")
        }
        """,
        "Mutation.user",
        "Resolve it with a connector call or a source schema.",
        """
        type Mutation {
            user: UserMutations @http(source: "crm", method: POST, route: "/user", selection: "{ id }")
        }

        type UserMutations {
            id: ID!
            touch(id: ID! @require(field: "id")): Int
                @http(source: "crm", method: POST, route: "/users/{$args.id}/touch", selection: "value")
        }
        """)]
    public void Compose_Should_SucceedAfterAdvice_When_MapOnMutationRootIsRejected(
        string types,
        string coordinate,
        string advice,
        string advised)
    {
        // arrange

        // act
        var rejected = ComposeSingleError(types);
        var (isSuccess, log) = ComposeCrm(advised);

        // assert
        Assert.Equal(LogEntryCodes.ConnectorMapOnMutationRoot, rejected.Code);
        Assert.Equal(coordinate, rejected.Coordinate?.ToString());
        Assert.Equal(
            $"The field '{coordinate}' in schema 'crm' uses '@map', but a root mutation field must "
            + $"be resolved by a call. {advice}",
            rejected.Message);
        Assert.True(isSuccess);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void Compose_Should_SucceedAfterAdvice_When_MapOnMutationRootReturnsNestedGroupingType()
    {
        // arrange
        const string nested =
            """
            type Mutation {
                user: UserMutations @map(selection: "{}")
            }

            type UserMutations {
                orders: OrderMutations @map(selection: "{}")
            }

            type OrderMutations {
                touch: Int @http(source: "crm", method: POST, route: "/orders/touch", selection: "value")
            }
            """;
        const string firstStep =
            """
            type Mutation {
                orders: OrderMutations @map(selection: "{}")
            }

            type OrderMutations {
                touch: Int @http(source: "crm", method: POST, route: "/orders/touch", selection: "value")
            }
            """;
        const string secondStep =
            """
            type Mutation {
                touch: Int @http(source: "crm", method: POST, route: "/orders/touch", selection: "value")
            }
            """;

        // act
        var first = ComposeSingleError(nested);
        var second = ComposeSingleError(firstStep);
        var (isSuccess, log) = ComposeCrm(secondStep);

        // assert
        Assert.Equal(
            "The field 'Mutation.user' in schema 'crm' uses '@map', but a root mutation field must be "
            + "resolved by a call. Declare its fields directly on 'Mutation'.",
            first.Message);
        Assert.Equal(
            "The field 'Mutation.orders' in schema 'crm' uses '@map', but a root mutation field must be "
            + "resolved by a call. Declare its fields directly on 'Mutation'.",
            second.Message);
        Assert.True(isSuccess);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void Compose_Should_SucceedAfterAdvice_When_MapOnMutationRootReturnsTypeOfMapFields()
    {
        // arrange
        const string grouped =
            """
            type Mutation {
                user: UserMutations @map(selection: "{}")
            }

            type UserMutations {
                count: Int @map(selection: "$(1)")
            }
            """;
        const string firstStep =
            """
            type Mutation {
                count: Int @map(selection: "$(1)")
            }
            """;
        const string secondStep =
            """
            type Mutation {
                count: Int @http(source: "crm", method: POST, route: "/count", selection: "value")
            }
            """;

        // act
        var first = ComposeSingleError(grouped);
        var second = ComposeSingleError(firstStep);
        var (isSuccess, log) = ComposeCrm(secondStep);

        // assert
        Assert.Equal(
            "The field 'Mutation.user' in schema 'crm' uses '@map', but a root mutation field must be "
            + "resolved by a call. Declare its fields directly on 'Mutation'.",
            first.Message);
        Assert.Equal(
            "The field 'Mutation.count' in schema 'crm' uses '@map', but a root mutation field must be "
            + "resolved by a call. Resolve it with a connector call or a source schema.",
            second.Message);
        Assert.True(isSuccess);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void Split_Should_RecordRequirement_When_RequirementBecomesKey()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                type Query {
                    userById(id: ID!): User
                        @lookup
                        @http(route: "/users/{$args.id}", selection: "{ id }")
                }

                type User {
                    id: ID!
                    orders(userId: ID! @require(field: "id"), first: Int): [Order]
                        @http(route: "/users/{$args.userId}/orders", selection: "items[{ id }]")
                }

                type Order {
                    id: ID!
                }
                """));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        var requirement = Assert.Single(
            result.Value.Single(s => s.Name == "crm_User_orders_0")
                .Features.GetRequired<ConnectorRequirementMetadata>().Requirements);
        Assert.Equal(new ConnectorRequirement("userId", "id"), requirement);
    }

    [Fact]
    public void Split_Should_KeepRequire_When_RequirementReadsNonLeafField()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(route: "https://api.example.com/users/{$args.id}", selection: "{ id address: { city street } }")
            }

            type User {
                id: ID!
                address: Address
                shipping(city: String @require(field: "address.city")): Float
                    @http(route: "https://api.example.com/shipping/{$args.city}", selection: "price")
            }

            type Address {
                city: String
                street: String
            }
            """);

        // act
        var splitResult = ConnectorSchemaSplitter.Split(
            ParseAndPreprocess(sourceSchemaText),
            new CompositionLog());
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        Print(splitResult.Value.Single(s => s.Name == "crm_User_shipping_0")).MatchInlineSnapshot(
            """
            # crm_User_shipping_0

            type Address {
              city: String @external
            }

            type Query {
              fusion__lookup_userById(id: ID! @is(field: "id")): User @internal @lookup
            }

            type User @key(fields: "id") {
              id: ID! @shareable
              address: Address @external
              shipping(city: String @require(field: "address.city")): Float
                @http(
                  route: "https://api.example.com/shipping/{$args.city}"
                  selection: "price"
                )
            }
            """);
    }

    [Fact]
    public void Split_Should_KeepRequire_When_RequirementReadsContextPath()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "shop",
                // lang=graphql
                """
                type Query {
                    userById(id: ID!): User
                        @lookup
                        @http(route: "/users/{$args.id}", selection: "{ id currency }")
                    productById(id: ID!): Product
                        @lookup
                        @http(route: "/products/{$args.id}", selection: "{ id }")
                }

                type User @context(name: "userContext") {
                    id: ID!
                    currency: String
                }

                type Product {
                    id: ID!
                    price(currency: String @require(field: "$userContext.currency")): Float
                        @http(route: "/prices?currency={$args.currency}", selection: "amount")
                }
                """));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        Print(result.Value.Single(s => s.Name == "shop_Product_price_0")).MatchInlineSnapshot(
            """
            # shop_Product_price_0

            type Product @key(fields: "id") {
              id: ID! @shareable
              price(currency: String @require(field: "$userContext.currency")): Float
                @http(route: "/prices?currency={$args.currency}", selection: "amount")
            }

            type Query {
              fusion__lookup_productById(id: ID! @is(field: "id")): Product
                @internal
                @lookup
            }
            """);
    }

    [Theory]
    [InlineData(
        """
        r: JSON @require(field: "{ a: id->trim() }")
        """,
        """
        type User
          @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
          @fusion__type(schema: CRM_USER_ORDERS_0)
          @fusion__lookup(
            schema: CRM_QUERY_USER_BY_ID_0
            key: "id"
            field: "userById(id: ID!): User"
            map: ["id"]
            path: null
            internal: false
          )
          @fusion__lookup(
            schema: CRM_USER_ORDERS_0
            key: "id"
            field: "fusion__lookup_userById(id: ID!): User"
            map: ["id"]
            path: null
            internal: true
          ) {
          id: ID!
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0)
          region: String @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          tags: [String] @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          data: JSON @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          address: Address @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          orders: [Order]
            @fusion__field(schema: CRM_USER_ORDERS_0)
            @fusion__http(
              schema: CRM_USER_ORDERS_0
              source: "crm"
              method: "POST"
              route: "/users/{$args.userId}/orders"
              body: "{ r: $args.r }"
              selection: "items[{ id }]"
              requirements: [
                { argument: "userId", map: "id" }
                { argument: "r", map: "{ a: id->trim() }" }
              ]
            )
        }
        """)]
    [InlineData(
        """
        r: Int @require(field: "id->parseInt()")
        """,
        """
        type User
          @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
          @fusion__type(schema: CRM_USER_ORDERS_0)
          @fusion__lookup(
            schema: CRM_QUERY_USER_BY_ID_0
            key: "id"
            field: "userById(id: ID!): User"
            map: ["id"]
            path: null
            internal: false
          )
          @fusion__lookup(
            schema: CRM_USER_ORDERS_0
            key: "id"
            field: "fusion__lookup_userById(id: ID!): User"
            map: ["id"]
            path: null
            internal: true
          ) {
          id: ID!
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0)
          region: String @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          tags: [String] @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          data: JSON @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          address: Address @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          orders: [Order]
            @fusion__field(schema: CRM_USER_ORDERS_0)
            @fusion__http(
              schema: CRM_USER_ORDERS_0
              source: "crm"
              method: "POST"
              route: "/users/{$args.userId}/orders"
              body: "{ r: $args.r }"
              selection: "items[{ id }]"
              requirements: [
                { argument: "userId", map: "id" }
                { argument: "r", map: "id->parseInt()" }
              ]
            )
        }
        """)]
    [InlineData(
        """
        r: JSON @require(field: "$context.http.request.headers")
        """,
        """
        type User
          @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
          @fusion__type(schema: CRM_USER_ORDERS_0)
          @fusion__lookup(
            schema: CRM_QUERY_USER_BY_ID_0
            key: "id"
            field: "userById(id: ID!): User"
            map: ["id"]
            path: null
            internal: false
          )
          @fusion__lookup(
            schema: CRM_USER_ORDERS_0
            key: "id"
            field: "fusion__lookup_userById(id: ID!): User"
            map: ["id"]
            path: null
            internal: true
          ) {
          id: ID!
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0)
          region: String @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          tags: [String] @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          data: JSON @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          address: Address @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          orders: [Order]
            @fusion__field(schema: CRM_USER_ORDERS_0)
            @fusion__http(
              schema: CRM_USER_ORDERS_0
              source: "crm"
              method: "POST"
              route: "/users/{$args.userId}/orders"
              body: "{ r: $args.r }"
              selection: "items[{ id }]"
              requirements: [
                { argument: "userId", map: "id" }
                { argument: "r", map: "$context.http.request.headers" }
              ]
            )
        }
        """)]
    [InlineData(
        """
        r: JSON @require(field: "{ a: region, b: $context.http.request.headers }")
        """,
        """
        type User
          @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
          @fusion__type(schema: CRM_USER_ORDERS_0)
          @fusion__lookup(
            schema: CRM_QUERY_USER_BY_ID_0
            key: "id"
            field: "userById(id: ID!): User"
            map: ["id"]
            path: null
            internal: false
          )
          @fusion__lookup(
            schema: CRM_USER_ORDERS_0
            key: "id region"
            field: "fusion__lookup_userByIdAndRegion(id: ID! region: String): User"
            map: ["id", "region"]
            path: null
            internal: true
          ) {
          id: ID!
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0)
          region: String
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0)
          tags: [String] @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          data: JSON @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          address: Address @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          orders: [Order]
            @fusion__field(schema: CRM_USER_ORDERS_0)
            @fusion__http(
              schema: CRM_USER_ORDERS_0
              source: "crm"
              method: "POST"
              route: "/users/{$args.userId}/orders"
              body: "{ r: $args.r }"
              selection: "items[{ id }]"
              requirements: [
                { argument: "userId", map: "id" }
                {
                  argument: "r"
                  map: "{ a: region, b: $context.http.request.headers }"
                }
              ]
            )
        }
        """)]
    [InlineData(
        """
        r: Int @require(field: "$(1)")
        """,
        """
        type User
          @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
          @fusion__type(schema: CRM_USER_ORDERS_0)
          @fusion__lookup(
            schema: CRM_QUERY_USER_BY_ID_0
            key: "id"
            field: "userById(id: ID!): User"
            map: ["id"]
            path: null
            internal: false
          )
          @fusion__lookup(
            schema: CRM_USER_ORDERS_0
            key: "id"
            field: "fusion__lookup_userById(id: ID!): User"
            map: ["id"]
            path: null
            internal: true
          ) {
          id: ID!
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0)
          region: String @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          tags: [String] @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          data: JSON @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          address: Address @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          orders: [Order]
            @fusion__field(schema: CRM_USER_ORDERS_0)
            @fusion__http(
              schema: CRM_USER_ORDERS_0
              source: "crm"
              method: "POST"
              route: "/users/{$args.userId}/orders"
              body: "{ r: $args.r }"
              selection: "items[{ id }]"
              requirements: [
                { argument: "userId", map: "id" }
                { argument: "r", map: "$(1)" }
              ]
            )
        }
        """)]
    [InlineData(
        """
        r: JSON @require(field: "id ?? region")
        """,
        """
        type User
          @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
          @fusion__type(schema: CRM_USER_ORDERS_0)
          @fusion__lookup(
            schema: CRM_QUERY_USER_BY_ID_0
            key: "id"
            field: "userById(id: ID!): User"
            map: ["id"]
            path: null
            internal: false
          )
          @fusion__lookup(
            schema: CRM_USER_ORDERS_0
            key: "id region"
            field: "fusion__lookup_userByIdAndRegion(id: ID! region: String): User"
            map: ["id", "region"]
            path: null
            internal: true
          ) {
          id: ID!
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0)
          region: String
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0)
          tags: [String] @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          data: JSON @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          address: Address @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          orders: [Order]
            @fusion__field(schema: CRM_USER_ORDERS_0)
            @fusion__http(
              schema: CRM_USER_ORDERS_0
              source: "crm"
              method: "POST"
              route: "/users/{$args.userId}/orders"
              body: "{ r: $args.r }"
              selection: "items[{ id }]"
              requirements: [
                { argument: "userId", map: "id" }
                { argument: "r", map: "id ?? region" }
              ]
            )
        }
        """)]
    [InlineData(
        """
        r: JSON @require(field: "{ a: id, b: region->trim() }")
        """,
        """
        type User
          @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
          @fusion__type(schema: CRM_USER_ORDERS_0)
          @fusion__lookup(
            schema: CRM_QUERY_USER_BY_ID_0
            key: "id"
            field: "userById(id: ID!): User"
            map: ["id"]
            path: null
            internal: false
          )
          @fusion__lookup(
            schema: CRM_USER_ORDERS_0
            key: "id region"
            field: "fusion__lookup_userByIdAndRegion(id: ID! region: String): User"
            map: ["id", "region"]
            path: null
            internal: true
          ) {
          id: ID!
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0)
          region: String
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0)
          tags: [String] @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          data: JSON @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          address: Address @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          orders: [Order]
            @fusion__field(schema: CRM_USER_ORDERS_0)
            @fusion__http(
              schema: CRM_USER_ORDERS_0
              source: "crm"
              method: "POST"
              route: "/users/{$args.userId}/orders"
              body: "{ r: $args.r }"
              selection: "items[{ id }]"
              requirements: [
                { argument: "userId", map: "id" }
                { argument: "r", map: "{ a: id, b: region->trim() }" }
              ]
            )
        }
        """)]
    [InlineData(
        """
        r: JSON @require(field: "{ a: id, b: region ?? $('x') }")
        """,
        """
        type User
          @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
          @fusion__type(schema: CRM_USER_ORDERS_0)
          @fusion__lookup(
            schema: CRM_QUERY_USER_BY_ID_0
            key: "id"
            field: "userById(id: ID!): User"
            map: ["id"]
            path: null
            internal: false
          )
          @fusion__lookup(
            schema: CRM_USER_ORDERS_0
            key: "id region"
            field: "fusion__lookup_userByIdAndRegion(id: ID! region: String): User"
            map: ["id", "region"]
            path: null
            internal: true
          ) {
          id: ID!
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0)
          region: String
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0)
          tags: [String] @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          data: JSON @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          address: Address @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          orders: [Order]
            @fusion__field(schema: CRM_USER_ORDERS_0)
            @fusion__http(
              schema: CRM_USER_ORDERS_0
              source: "crm"
              method: "POST"
              route: "/users/{$args.userId}/orders"
              body: "{ r: $args.r }"
              selection: "items[{ id }]"
              requirements: [
                { argument: "userId", map: "id" }
                { argument: "r", map: "{ a: id, b: region ?? $('x') }" }
              ]
            )
        }
        """)]
    [InlineData(
        """
        r: JSON @require(field: "tags->filter(region => region->eq('eu'))")
        """,
        """
        type User
          @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
          @fusion__type(schema: CRM_USER_ORDERS_0)
          @fusion__lookup(
            schema: CRM_QUERY_USER_BY_ID_0
            key: "id"
            field: "userById(id: ID!): User"
            map: ["id"]
            path: null
            internal: false
          )
          @fusion__lookup(
            schema: CRM_USER_ORDERS_0
            key: "id tags"
            field: "fusion__lookup_userByIdAndTags(id: ID! tags: [String]): User"
            map: ["id", "tags"]
            path: null
            internal: true
          ) {
          id: ID!
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0)
          region: String @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          tags: [String]
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0)
          data: JSON @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          address: Address @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          orders: [Order]
            @fusion__field(schema: CRM_USER_ORDERS_0)
            @fusion__http(
              schema: CRM_USER_ORDERS_0
              source: "crm"
              method: "POST"
              route: "/users/{$args.userId}/orders"
              body: "{ r: $args.r }"
              selection: "items[{ id }]"
              requirements: [
                { argument: "userId", map: "id" }
                { argument: "r", map: "tags->filter(region => region->eq('eu'))" }
              ]
            )
        }
        """)]
    [InlineData(
        """
        r: JSON @require(field: "$('{}')->jsonParse()->entries()")
        """,
        """
        type User
          @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
          @fusion__type(schema: CRM_USER_ORDERS_0)
          @fusion__lookup(
            schema: CRM_QUERY_USER_BY_ID_0
            key: "id"
            field: "userById(id: ID!): User"
            map: ["id"]
            path: null
            internal: false
          )
          @fusion__lookup(
            schema: CRM_USER_ORDERS_0
            key: "id"
            field: "fusion__lookup_userById(id: ID!): User"
            map: ["id"]
            path: null
            internal: true
          ) {
          id: ID!
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0)
          region: String @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          tags: [String] @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          data: JSON @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          address: Address @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          orders: [Order]
            @fusion__field(schema: CRM_USER_ORDERS_0)
            @fusion__http(
              schema: CRM_USER_ORDERS_0
              source: "crm"
              method: "POST"
              route: "/users/{$args.userId}/orders"
              body: "{ r: $args.r }"
              selection: "items[{ id }]"
              requirements: [
                { argument: "userId", map: "id" }
                { argument: "r", map: "$('{}')->jsonParse()->entries()" }
              ]
            )
        }
        """)]
    [InlineData(
        """
        r: JSON @require(field: "data->keysToCamelCase()")
        """,
        """
        type User
          @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
          @fusion__type(schema: CRM_USER_ORDERS_0)
          @fusion__lookup(
            schema: CRM_QUERY_USER_BY_ID_0
            key: "id"
            field: "userById(id: ID!): User"
            map: ["id"]
            path: null
            internal: false
          )
          @fusion__lookup(
            schema: CRM_USER_ORDERS_0
            key: "id data"
            field: "fusion__lookup_userByIdAndData(id: ID! data: JSON): User"
            map: ["id", "data"]
            path: null
            internal: true
          ) {
          id: ID!
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0)
          region: String @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          tags: [String] @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          data: JSON
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0)
          address: Address @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          orders: [Order]
            @fusion__field(schema: CRM_USER_ORDERS_0)
            @fusion__http(
              schema: CRM_USER_ORDERS_0
              source: "crm"
              method: "POST"
              route: "/users/{$args.userId}/orders"
              body: "{ r: $args.r }"
              selection: "items[{ id }]"
              requirements: [
                { argument: "userId", map: "id" }
                { argument: "r", map: "data->keysToCamelCase()" }
              ]
            )
        }
        """)]
    [InlineData(
        """
        r: String @require(field: "address.city->trim()")
        """,
        """
        type User
          @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
          @fusion__type(schema: CRM_USER_ORDERS_0)
          @fusion__lookup(
            schema: CRM_QUERY_USER_BY_ID_0
            key: "id"
            field: "userById(id: ID!): User"
            map: ["id"]
            path: null
            internal: false
          )
          @fusion__lookup(
            schema: CRM_USER_ORDERS_0
            key: "id"
            field: "fusion__lookup_userById(id: ID!): User"
            map: ["id"]
            path: null
            internal: true
          ) {
          id: ID!
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0)
          region: String @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          tags: [String] @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          data: JSON @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
          address: Address
            @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            @fusion__field(schema: CRM_USER_ORDERS_0, partial: true)
          orders: [Order]
            @fusion__field(schema: CRM_USER_ORDERS_0)
            @fusion__http(
              schema: CRM_USER_ORDERS_0
              source: "crm"
              method: "POST"
              route: "/users/{$args.userId}/orders"
              body: "{ r: $args.r }"
              selection: "items[{ id }]"
              requirements: [{ argument: "userId", map: "id" }]
            )
            @fusion__requires(
              schema: CRM_USER_ORDERS_0
              requirements: "address { city }"
              field: "orders(r: String): [Order]"
              map: ["address.city->trim()"]
            )
        }
        """)]
    public void Compose_Should_PlaceRequirement_When_MapReadsParentFieldsInsideExtendedSyntax(
        string argument,
        string expected)
    {
        // arrange
        var sourceSchemaText = CreateRequirementSchema(argument);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty, string.Join("\n", log.Select(e => e.Message)));
        Assert.True(result.IsSuccess);
        result.Value.Types["User"].ToString().MatchInlineSnapshot(expected);
    }

    [Theory]
    [InlineData(
        """
        r: JSON @require(field: "{ a: id, b: missing->trim() }")
        """,
        """
        REQUIRE_INVALID_FIELDS: Expected an input object type but found 'JSON'.
        The required field 'User.id' must not be served by the requiring source schema 'crm_User_orders_0'.
        """)]
    [InlineData(
        """
        r: JSON @require(field: "{ a: id, b: address.city->trim() }")
        """,
        """
        REQUIRE_INVALID_FIELDS: Expected an input object type but found 'JSON'.
        The required field 'User.id' must not be served by the requiring source schema 'crm_User_orders_0'.
        """)]
    public void Compose_Should_Fail_When_ObjectMapReadsANonKeyFieldInsideAFunction(
        string argument,
        string expected)
    {
        // arrange
        var sourceSchemaText = CreateRequirementSchema(argument);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(result.IsFailure);
        var error = Assert.Single(log);
        var details = (IEnumerable<string>)error.Extensions["errors"]!;
        $"{error.Code}: {string.Join("\n", details)}".MatchInlineSnapshot(expected);
    }

    [Fact]
    public void Split_Should_KeyLookupByEnumField_When_RequirementReadsEnumField()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(route: "https://api.example.com/users/{$args.id}", selection: "{ id tier }")
            }

            type User {
                id: ID!
                tier: Tier
                benefits(tier: Tier @require(field: "tier")): [String]
                    @http(route: "https://api.example.com/tiers/{$args.tier}/benefits", selection: "items")
            }

            enum Tier {
                GOLD
                SILVER
            }
            """);

        // act
        var splitResult = ConnectorSchemaSplitter.Split(
            ParseAndPreprocess(sourceSchemaText),
            new CompositionLog());
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        Print(splitResult.Value.Single(s => s.Name == "crm_User_benefits_0")).MatchInlineSnapshot(
            """
            # crm_User_benefits_0

            type Query {
              fusion__lookup_userByTier(tier: Tier @is(field: "tier")): User
                @internal
                @lookup
            }

            enum Tier {
              GOLD
              SILVER
            }

            type User {
              tier: Tier @shareable
              benefits: [String]
                @http(
                  route: "https://api.example.com/tiers/{$args.tier}/benefits"
                  selection: "items"
                )
            }
            """);
    }

    [Fact]
    public void Split_Should_KeyLookupByListField_When_RequirementReadsListField()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(route: "https://api.example.com/users/{$args.id}", selection: "{ id roles }")
            }

            type User {
                id: ID!
                roles: [String!]
                permissions(roles: [String!] @require(field: "roles")): [String]
                    @http(route: "https://api.example.com/permissions?roles={$args.roles}", selection: "items")
            }
            """);

        // act
        var splitResult = ConnectorSchemaSplitter.Split(
            ParseAndPreprocess(sourceSchemaText),
            new CompositionLog());
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        Print(splitResult.Value.Single(s => s.Name == "crm_User_permissions_0")).MatchInlineSnapshot(
            """
            # crm_User_permissions_0

            type Query {
              fusion__lookup_userByRoles(roles: [String!] @is(field: "roles")): User
                @internal
                @lookup
            }

            type User {
              roles: [String!] @shareable
              permissions: [String]
                @http(
                  route: "https://api.example.com/permissions?roles={$args.roles}"
                  selection: "items"
                )
            }
            """);
    }

    [Fact]
    public void Split_Should_LiftOnlyLeafRequirement_When_RequirementsAreMixed()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(route: "https://api.example.com/users/{$args.id}", selection: "{ id address: { city street } }")
            }

            type User {
                id: ID!
                address: Address
                shipping(
                    userId: ID! @require(field: "id")
                    city: String @require(field: "address.city")
                ): Float
                    @http(route: "https://api.example.com/users/{$args.userId}/shipping/{$args.city}", selection: "price")
            }

            type Address {
                city: String
                street: String
            }
            """);

        // act
        var splitResult = ConnectorSchemaSplitter.Split(
            ParseAndPreprocess(sourceSchemaText),
            new CompositionLog());
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        Print(splitResult.Value.Single(s => s.Name == "crm_User_shipping_0")).MatchInlineSnapshot(
            """
            # crm_User_shipping_0

            type Address {
              city: String @external
            }

            type Query {
              fusion__lookup_userById(id: ID! @is(field: "id")): User @internal @lookup
            }

            type User @key(fields: "id") {
              id: ID! @shareable
              address: Address @external
              shipping(city: String @require(field: "address.city")): Float
                @http(
                  route: "https://api.example.com/users/{$args.userId}/shipping/{$args.city}"
                  selection: "price"
                )
            }
            """);
    }

    [Fact]
    public void Split_Should_DropAuthoredKey_When_GeneratedSchemaDoesNotKeepKeyFields()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                type Query {
                    userByEmail(email: String!): User
                        @lookup
                        @http(route: "/users?email={$args.email}", selection: "{ email name }")
                }

                type User {
                    email: String!
                    name: String
                    accountId(email: String! @require(field: "email")): ID
                        @http(route: "/accounts?email={$args.email}", selection: "id")
                    orders(accountId: ID! @require(field: "accountId")): [Order]
                        @http(route: "/accounts/{$args.accountId}/orders", selection: "items[{ id }]")
                }

                type Order {
                    id: ID!
                }
                """));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        result.Value.Select(Print).MatchInlineSnapshots(
        [
            """
            # crm_Query_userByEmail_0

            type Query {
              userByEmail(email: String!): User
                @lookup
                @http(route: "/users?email={$args.email}", selection: "{ email name }")
            }

            type User @key(fields: "email") {
              email: String! @shareable
              name: String
            }
            """,
            """
            # crm_User_accountId_0

            type Query {
              fusion__lookup_userByEmail(email: String! @is(field: "email")): User
                @internal
                @lookup
            }

            type User @key(fields: "email") {
              email: String! @shareable
              accountId: ID
                @http(route: "/accounts?email={$args.email}", selection: "id")
                @shareable
            }
            """,
            """
            # crm_User_orders_0

            type Order {
              id: ID!
            }

            type Query {
              fusion__lookup_userByAccountId(accountId: ID @is(field: "accountId")): User
                @internal
                @lookup
            }

            type User {
              accountId: ID @shareable
              orders: [Order]
                @http(
                  route: "/accounts/{$args.accountId}/orders"
                  selection: "items[{ id }]"
                )
            }
            """
        ]);
    }

    [Fact]
    public void Split_Should_KeepObjectExtensions_When_TypesAreOnlyExtended()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                extend type Query {
                    productById(id: ID!): Product
                        @lookup
                        @http(route: "/products/{$args.id}", selection: "{ id weight }")
                }

                extend type Product {
                    id: ID!
                    weight: Int
                    tags: [String]
                }
                """));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        result.Value.Select(Print).MatchInlineSnapshots(
        [
            """
            # crm_Query_productById_0

            type Product @key(fields: "id") {
              id: ID!
              weight: Int
            }

            type Query {
              productById(id: ID!): Product
                @lookup
                @http(route: "/products/{$args.id}", selection: "{ id weight }")
            }
            """
        ]);
    }

    [Fact]
    public void Split_Should_KeepInterfaceAndUnionExtensions_When_TypesAreOnlyExtended()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                type Query {
                    node(id: ID!): Node
                        @http(route: "/nodes/{$args.id}", selection: "{ id }")
                    search: [SearchResult]
                        @http(route: "/search", selection: "[{ id }]")
                }

                extend interface Node {
                    id: ID!
                }

                type Product implements Node {
                    id: ID!
                }

                extend union SearchResult = Product
                """));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        result.Value.Select(Print).MatchInlineSnapshots(
        [
            """
            # crm_Query_node_0

            interface Node {
              id: ID!
            }

            type Product implements Node {
              id: ID! @shareable
            }

            type Query {
              node(id: ID!): Node @http(route: "/nodes/{$args.id}", selection: "{ id }")
            }
            """,
            """
            # crm_Query_search_0

            type Product {
              id: ID! @shareable
            }

            type Query {
              search: [SearchResult] @http(route: "/search", selection: "[{ id }]")
            }

            union SearchResult = Product
            """
        ]);
    }

    [Fact]
    public void Split_Should_KeepEnumInputAndScalarExtensions_When_TypesAreOnlyExtended()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                type Query {
                    products(filter: ProductFilter, sort: Sort): [Product]
                        @http(route: "/products", selection: "[{ id sku }]")
                }

                type Product {
                    id: ID!
                    sku: Sku
                }

                extend input ProductFilter {
                    name: String
                }

                extend enum Sort {
                    NAME
                }

                extend scalar Sku @specifiedBy(url: "https://example.com/sku")
                """));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        result.Value.Select(Print).MatchInlineSnapshots(
        [
            """
            # crm_Query_products_0

            type Product {
              id: ID!
              sku: Sku
            }

            input ProductFilter {
              name: String
            }

            type Query {
              products(filter: ProductFilter, sort: Sort): [Product]
                @http(route: "/products", selection: "[{ id sku }]")
            }

            scalar Sku @specifiedBy(url: "https://example.com/sku")

            enum Sort {
              NAME
            }
            """
        ]);
    }

    [Fact]
    public void Compose_Should_ExposeExtendedType_When_ConnectorSchemaExtendsType()
    {
        // arrange
        var source = new SourceSchemaText(
            "users",
            // lang=graphql
            """
            type Query {
                product(id: ID!): Product
                    @http(route: "https://example.com/p/{$args.id}", selection: "{ id weight }")
            }

            extend type Product {
                id: ID!
                weight: Int
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([source]);

        // assert
        Assert.True(result.IsSuccess, string.Join(Environment.NewLine, log.Select(e => e.Message)));
        var field = result.Value.QueryType!.Fields["product"];
        Assert.Equal("Product", Assert.IsType<MutableObjectTypeDefinition>(field.Type).Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("schema { query: Query }")]
    public void Split_Should_KeepSchemaDirectives_When_SchemaIsExtended(string schemaDefinition)
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                $$"""
                {{schemaDefinition}}

                extend schema @httpSource(name: "crm", baseUrl: "https://crm.example.com")

                type Query {
                    productById(id: ID!): Product
                        @lookup
                        @http(source: "crm", route: "/products/{$args.id}", selection: "{ id }")
                }

                type Product {
                    id: ID!
                }
                """));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        var generated = Assert.Single(result.Value);
        Assert.Equal("crm_Query_productById_0", generated.Name);
        Assert.True(generated.Directives.ContainsName("httpSource"));
    }

    [Fact]
    public void Split_Should_KeepSchemaDirectives_When_SchemaHasNoRootType()
    {
        // arrange
        var schemas = ParseAndPreprocess(CreateSchemaWithoutRootType());

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        var generated = Assert.Single(result.Value);
        Assert.Equal("crm_User_orders_0", generated.Name);
        Assert.True(generated.Directives.ContainsName("httpSource"));
    }

    [Fact]
    public void Compose_Should_DeclareHttpSource_When_SchemaHasNoRootType()
    {
        // arrange
        var users = new SourceSchemaText(
            "users",
            // lang=graphql
            """
            type Query {
                userById(id: ID!): User @lookup
            }

            type User @key(fields: "id") {
                id: ID!
                name: String
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas(
            [CreateSchemaWithoutRootType(), users]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        Assert.True(result.Value.Directives.ContainsName("fusion__http_source"));
    }

    [Fact]
    public void Split_Should_SkipConnector_When_SelectionProvidesNoField()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                type Query {
                    userById(id: ID!): User
                        @lookup
                        @http(route: "/users/{$args.id}", selection: "{ id }")
                    users: [User] @http(route: "/users", selection: "{}")
                }

                type User {
                    id: ID!
                }
                """));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        Assert.Equal("crm_Query_userById_0", Assert.Single(result.Value).Name);
    }

    [Fact]
    public void Split_Should_KeepProvidedFields_When_SelectionUsesExtendedSyntax()
    {
        // arrange
        var schemas = ParseAndPreprocess(new SourceSchemaText("crm", """
            type Query {
                user: User @http(
                    route: "https://crm.example.com/user"
                    selection: "users->first().{ id name } ?? $({ id: 0 }).{ id name }"
                )
            }

            type User {
                id: ID!
                name: String
                unselected: String
            }
            """));
        var log = new CompositionLog();

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, log);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
        var user = Assert.IsType<MutableObjectTypeDefinition>(Assert.Single(result.Value).Types["User"]);
        Assert.Equal(["id", "name"], user.Fields.AsEnumerable().Select(field => field.Name));
    }

    [Fact]
    public void Compose_Should_ReportMappingSyntax_When_SelectionCannotBeParsed()
    {
        // arrange
        var source = new SourceSchemaText("crm", """
            type Query {
                user: User @http(route: "https://crm.example.com/user", selection: "{ id")
            }

            type User {
                id: ID!
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([source]);

        // assert
        Assert.True(result.IsFailure);
        var error = Assert.Single(log);
        Assert.Equal("MAPPING_INVALID_SYNTAX", error.Code);
        Assert.Equal("Query.user", error.Coordinate.ToString());
        Assert.Equal("crm", error.Schema?.Name);
    }

    [Fact]
    public void Compose_Should_ReportOnlyParserError_When_SelectionCannotBeParsed()
    {
        // arrange
        var source = CreateSelectionSchema("self", "User", "{ id name");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([source]);

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(
            "'mapping text' is not allowed in 'selection' ('crm', 'User.self', 1:10): "
            + "Expected a 'Name'-token, but found a 'EndOfFile'-token.",
            Assert.Single(log).Message);
    }

    [Fact]
    public void Split_Should_ProvideNoField_When_SelectionCannotBeParsed()
    {
        // arrange
        var schemas = ParseAndPreprocess(CreateSelectionSchema("self", "User", "{ id name"));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        Print(result.Value.Single(s => s.Name == "crm_User_self_0")).MatchInlineSnapshot(
            """"
            # crm_User_self_0

            type Query {
              fusion__lookup_userByKey(key: ID! @is(field: "key")): User @internal @lookup
            }

            type User @key(fields: "key") {
              key: ID! @shareable
              self: User
                @http(
                  route: "https://crm.example.com/users/{$args.key}"
                  selection: """
                  { id name
                  """
                )
            }
            """");
    }

    [Fact]
    public void Split_Should_ProvideFieldsUnderTheirParents_When_SelectionIsNested()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            CreateSelectionSchema("self", "User", "items[{ id address: { city } }]"));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        Print(result.Value.Single(s => s.Name == "crm_User_self_0")).MatchInlineSnapshot(
            """"
            # crm_User_self_0

            type Address {
              city: String
            }

            type Query {
              fusion__lookup_userByKey(key: ID! @is(field: "key")): User @internal @lookup
            }

            type User @key(fields: "key") {
              key: ID! @shareable
              id: ID! @external
              address: Address @external
              self: User
                @http(
                  route: "https://crm.example.com/users/{$args.key}"
                  selection: """
                  items[{ id address: { city } }]
                  """
                )
                @provides(fields: "id address { city }")
            }
            """");
    }

    [Fact]
    public void Split_Should_ProvideElementFields_When_SelectionIsRootList()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            CreateSelectionSchema("friends", "[User!]!", "[{ id name }]"));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        Print(result.Value.Single(s => s.Name == "crm_User_friends_0")).MatchInlineSnapshot(
            """"
            # crm_User_friends_0

            type Query {
              fusion__lookup_userByKey(key: ID! @is(field: "key")): User @internal @lookup
            }

            type User @key(fields: "key") {
              key: ID! @shareable
              id: ID! @external
              name: String @external
              friends: [User!]!
                @http(
                  route: "https://crm.example.com/users/{$args.key}"
                  selection: """
                  [{ id name }]
                  """
                )
                @provides(fields: "id name")
            }
            """");
    }

    [Fact]
    public void Split_Should_KeepProvidedFields_When_SelectionReadsQuotedKeys()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            CreateSelectionSchema(
                "self",
                "User",
                "{ id: 'user-id' address: 'home-address'.{ city: 'city-name' } }"));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        var user = Assert.IsType<MutableObjectTypeDefinition>(
            result.Value.Single(s => s.Name == "crm_User_self_0").Types["User"]);
        Assert.Equal("id address { city }", GetProvides(user.Fields["self"]));
    }

    [Fact]
    public void Split_Should_ProvideFieldsOfPossibleTypes_When_ConnectorReturnsAbstractType()
    {
        // arrange
        var schemas = ParseAndPreprocess(CreateSelectionSchema("node", "Node", "{ id }"));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        Print(result.Value.Single(s => s.Name == "crm_User_node_0")).MatchInlineSnapshot(
            """"
            # crm_User_node_0

            interface Node {
              id: ID!
            }

            type Query {
              fusion__lookup_userByKey(key: ID! @is(field: "key")): User @internal @lookup
            }

            type User implements Node @key(fields: "key") {
              key: ID! @shareable
              id: ID! @external
              node: Node
                @http(
                  route: "https://crm.example.com/users/{$args.key}"
                  selection: """
                  { id }
                  """
                )
                @provides(fields: "... on User { id }")
            }
            """");
    }

    [Theory]
    [InlineData(
        """$({})->fusion__apollo_merge({ id: $(1) }, { address: $({})->fusion__apollo_merge({ city: $("N") }) }, { id: $(2) })""",
        "key,id,address,self",
        "id address { city }")]
    [InlineData(
        """[$({})->fusion__apollo_merge({ name: $("N") }, [$args.spread, $(["id"])])]""",
        "key,id,name,self",
        "name id")]
    [InlineData("""$({})->merge({ id: $(1) })""", "key,self", null)]
    [InlineData("""$(true)->fusion__apollo_merge({ id: $(1) })""", "key,self", null)]
    public void Split_Should_ProvideOnlyKeysOfOrderedApolloObjectMerge(
        string selection,
        string expectedFields,
        string? expectedProvides)
    {
        // arrange
        var schemas = ParseAndPreprocess(CreateSelectionSchema("self", "User", selection));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        var user = Assert.IsType<MutableObjectTypeDefinition>(
            result.Value.Single(s => s.Name == "crm_User_self_0").Types["User"]);
        Assert.Equal(
            expectedFields,
            string.Join(',', user.Fields.AsEnumerable().Select(f => f.Name)));
        Assert.Equal(expectedProvides, GetProvides(user.Fields["self"]));
    }

    [Theory]
    [InlineData(
        """$(true)->fusion__apollo_root()->fusion__apollo_spread_guard($args.a).{ name: $(1), id: $(true)->fusion__apollo_spread_key(0, "id") }""",
        "key,id,name,self",
        "name id")]
    [InlineData(
        """{ address: $args.value->fusion__apollo_project(x => $args.v->fusion__apollo_group()[{ value: { city: $(1) } }]->fusion__apollo_ungroup()) }""",
        "key,address,self",
        "address { city }")]
    [InlineData(
        """{ address: $(true)->fusion__apollo_merge($args.x->fusion__apollo_project(x => $args.v->fusion__apollo_group()[{ value: { city: $(1) } }]->fusion__apollo_ungroup()), $args.y->fusion__apollo_project(x1 => $args.v->fusion__apollo_group()[{ value: { city: $(2) } }]->fusion__apollo_ungroup())) }""",
        "key,address,self",
        "address { city }")]
    [InlineData(
        """$(true)->fusion__apollo_root()->fusion__apollo_prop("data")->fusion__apollo_as_object().{ id: $(1), name: $(2) }""",
        "key,id,name,self",
        "id name")]
    [InlineData(
        """$(true)->fusion__apollo_root()->fusion__apollo_prop("data")->fusion__apollo_project(x => $(true)->fusion__apollo_root()->fusion__apollo_group()[{ value: { id: $(1), name: $(2) } }]->fusion__apollo_ungroup())""",
        "key,id,name,self",
        "id name")]
    [InlineData(
        """$(true)->fusion__apollo_root()->fusion__apollo_prop("data")->fusion__apollo_as_list()[{ id: $(1), name: $(2) }]""",
        "key,id,name,self",
        "id name")]
    [InlineData(
        """$(true)->root()->spread_guard($args.a).{ name: $(1) }""",
        "key,name,self",
        "name")]
    [InlineData(
        """{ address: $args.value->first().{ city: $(1) } }""",
        "key,address,self",
        "address { city }")]
    public void Split_Should_ProvidePerKeyFields_When_ApolloFunctionsWrapTheObject(
        string selection,
        string expectedFields,
        string? expectedProvides)
    {
        // arrange
        var schemas = ParseAndPreprocess(CreateSelectionSchema("self", "User", selection));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        var user = Assert.IsType<MutableObjectTypeDefinition>(
            result.Value.Single(s => s.Name == "crm_User_self_0").Types["User"]);
        Assert.Equal(
            expectedFields,
            string.Join(',', user.Fields.AsEnumerable().Select(f => f.Name)));
        Assert.Equal(expectedProvides, GetProvides(user.Fields["self"]));
    }

    [Fact]
    public void Split_Should_ProvideMergeKeysUnderTheirParent_When_OrderedMergeIsProjected()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            CreateSelectionSchema(
                "self",
                "User",
                "{ address: $args.value->fusion__apollo_project("
                + "x => $({})->fusion__apollo_merge({ city: $(1) })) }"));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        Print(result.Value.Single(s => s.Name == "crm_User_self_0")).MatchInlineSnapshot(
            """"
            # crm_User_self_0

            type Address {
              city: String
            }

            type Query {
              fusion__lookup_userByKey(key: ID! @is(field: "key")): User @internal @lookup
            }

            type User @key(fields: "key") {
              key: ID! @shareable
              address: Address @external
              self: User
                @http(
                  route: "https://crm.example.com/users/{$args.key}"
                  selection: """
                  { address: $args.value->fusion__apollo_project(x => $({})->fusion__apollo_merge({ city: $(1) })) }
                  """
                )
                @provides(fields: "address { city }")
            }
            """");
    }

    [Fact]
    public void Split_Should_Fail_When_GeneratedSchemaNameIsTaken()
    {
        // arrange
        var log = new CompositionLog();
        var connectorSchema = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                type Query {
                    version: String @map(selection: "version")
                }
                """));
        var otherSchema = ParseAndPreprocess(
            new SourceSchemaText(
                "crm_Query_version_0",
                // lang=graphql
                """
                type Query {
                    a: String
                }
                """));

        // act
        var result = ConnectorSchemaSplitter.Split(connectorSchema.Union(otherSchema), log);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConflictingSourceSchemaName, entry.Code);
        Assert.Equal(
            "The source schema 'crm_Query_version_0' generated for the connector on "
            + "'Query.version' in schema 'crm' conflicts with the source schema name "
            + "'crm_Query_version_0'.",
            entry.Message);
    }

    [Fact]
    public void Split_Should_Fail_When_NoKeyForParentType()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                users: [User]
                    @http(source: "crm", route: "/users", selection: "items[{ id }]")
            }

            type User {
                id: ID!
                orders: [Order]
                    @http(source: "crm", route: "/orders", selection: "items[{ id }]")
            }

            type Order {
                id: ID!
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorParentKeyMissing, entry.Code);
        Assert.Equal(
            "The connector on 'User.orders' in schema 'crm' needs a key for 'User': "
            + "require a field of 'User' or declare a @lookup for it.",
            entry.Message);
    }

    [Fact]
    public void Split_Should_RemoveLookup_When_BatchLookupCoversPerEntityLookup()
    {
        // arrange
        var schemas = ParseAndPreprocess(CreateLookupSchema());
        var log = new CompositionLog();

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, log);

        // assert
        Assert.True(result.IsSuccess);
        Assert.True(log.IsEmpty);
        var single = result.Value.Single(s => s.Name == "crm_Query_userById_0");
        single.QueryType!.Fields["userById"].ToString().MatchInlineSnapshot(
            """
            userById(userId: ID!): User
              @http(
                source: "crm"
                route: "/users/{$args.userId}"
                selection: "{ id profile: { name } }"
              )
            """);
    }

    [Fact]
    public void Split_Should_GenerateNoSchema_When_CoveredLookupIsInternal()
    {
        // arrange
        var schemas = ParseAndPreprocess(CreateLookupSchema(internalDirective: "@internal"));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        result.Value.Select(s => s.Name).MatchInlineSnapshots(["crm_Query_usersById_0"]);
    }

    [Fact]
    public void Split_Should_KeepLookup_When_PerEntityLookupProvidesMoreFields()
    {
        // arrange
        var schemas = ParseAndPreprocess(CreateLookupSchema(batchProfileFields: "nickname"));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        var single = result.Value.Single(s => s.Name == "crm_Query_userById_0");
        Assert.True(single.QueryType!.Fields["userById"].Directives.ContainsName("lookup"));
    }

    [Fact]
    public void Split_Should_KeepLookup_When_KeysDiffer()
    {
        // arrange
        var schemas = ParseAndPreprocess(CreateLookupSchema(batchKey: "externalId"));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        var single = result.Value.Single(s => s.Name == "crm_Query_userById_0");
        Assert.True(single.QueryType!.Fields["userById"].Directives.ContainsName("lookup"));
    }

    [Fact]
    public void Compose_Should_KeepPublicRootField_When_BatchLookupCoversPerEntityLookup()
    {
        // arrange
        var source = CreateLookupSchema();

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([source]);

        // assert
        Assert.True(result.IsSuccess, string.Join(Environment.NewLine, log.Select(e => e.Message)));
        var field = result.Value.QueryType!.Fields["userById"];
        Assert.Equal("User", Assert.IsType<MutableObjectTypeDefinition>(field.Type).Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Split_Should_RequireQueryReachability_When_ComparingBatchLookup(bool queryReachable)
    {
        // arrange
        const string batchField = """
            usersById(ids: [ID!]! @is(field: "id")): [User]
                @lookup @batch @internal
                @http(route: "https://crm.example.com/users?ids={$args.ids}", selection: "items[{ id name }]")
            """;
        var queryGroup = queryReachable ? "users: UserQueries @map(selection: \"{}\")" : "";
        var batchType = queryReachable ? "UserQueries" : "Mutation";
        var schemas = ParseAndPreprocess(new SourceSchemaText(
            "crm",
            $$"""
            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(route: "https://crm.example.com/users/{$args.id}", selection: "{ id name }")
                {{queryGroup}}
            }

            type {{batchType}} {
                {{batchField}}
            }

            type User {
                id: ID!
                name: String
            }
            """));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        var single = result.Value.Single(s => s.Name == "crm_Query_userById_0");
        Assert.Equal(!queryReachable, single.QueryType!.Fields["userById"].Directives.ContainsName("lookup"));
    }

    [Fact]
    public void Split_Should_PreserveNonNullReturnType_When_BatchLookupCoversPerEntityLookup()
    {
        // arrange
        var schemas = ParseAndPreprocess(CreateLookupSchema(returnType: "User!"));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        var single = result.Value.Single(s => s.Name == "crm_Query_userById_0");
        single.QueryType!.Fields["userById"].ToString().MatchInlineSnapshot(
            """
            userById(userId: ID!): User!
              @http(
                source: "crm"
                route: "/users/{$args.userId}"
                selection: "{ id profile: { name } }"
              )
            """);
    }

    [Theory]
    [InlineData("")]
    [InlineData("@internal")]
    public void Compose_Should_ReportInvalidIsFieldType_When_BatchLookupMatches(string internalDirective)
    {
        // arrange
        var source = new SourceSchemaText(
            "crm",
            $$"""
            type Query {
                userById(id: ID! @is(field: 123)): User
                    @lookup {{internalDirective}}
                    @http(route: "https://crm.example.com/users/{$args.id}", selection: "{ id name }")
                usersById(ids: [ID!]! @is(field: "id")): [User]
                    @lookup @batch
                    @http(route: "https://crm.example.com/users?ids={$args.ids}", selection: "items[{ id name }]")
            }

            type User {
                id: ID!
                name: String
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([source]);

        // assert
        Assert.True(result.IsFailure);
        var error = Assert.Single(log);
        Assert.Equal("IS_INVALID_FIELD_TYPE", error.Code);
        Assert.Equal(
            "The @is directive on argument 'Query.userById(id:)' in schema 'crm_Query_userById_0' "
            + "must specify a string value for the 'field' argument.",
            error.Message);
    }

    private static LogEntry ComposeSingleError(
        string types,
        params SourceSchemaText[] additionalSchemas)
    {
        var (isSuccess, log) = ComposeCrm(types, additionalSchemas);

        Assert.False(isSuccess);

        return Assert.Single(log);
    }

    private static (bool IsSuccess, CompositionLog Log) ComposeCrm(
        string types,
        params SourceSchemaText[] additionalSchemas)
    {
        var crm = new SourceSchemaText(
            "crm",
            $$"""
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
                mutation: Mutation
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type User {
                id: ID!
                name: String
            }

            {{types}}
            """);

        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([crm, .. additionalSchemas]);

        return (result.IsSuccess, log);
    }

    private static SourceSchemaText CreateAccountsSchemaWithRootMutationField()
        => new(
            "accounts",
            // lang=graphql
            """
            type Query {
                accountById(id: ID!): User @lookup
            }

            type Mutation {
                ping: Int
            }

            type User @key(fields: "id") {
                id: ID!
            }
            """);

    private static SourceSchemaText CreateSchemaWithoutRootType()
        => new(
            "crm",
            // lang=graphql
            """
            extend schema @httpSource(name: "crm", baseUrl: "https://crm.example.com")

            type User @key(fields: "id") {
                id: ID!
                orders(userId: ID! @require(field: "id")): [Order]
                    @http(
                        source: "crm"
                        route: "/users/{$args.userId}/orders"
                        selection: "items[{ id }]"
                    )
            }

            type Order {
                id: ID!
            }
            """);

    private static SourceSchemaText CreateLookupSchema(
        string internalDirective = "",
        string batchProfileFields = "name nickname",
        string batchKey = "id",
        string returnType = "User")
        => new(
            "crm",
            $$"""
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                userById(userId: ID! @is(field: "id")): {{returnType}}
                    @lookup {{internalDirective}}
                    @http(source: "crm", route: "/users/{$args.userId}", selection: "{ id profile: { name } }")
                usersById(ids: [ID!]! @is(field: "{{batchKey}}")): [User]
                    @lookup @batch @internal
                    @http(
                        source: "crm"
                        route: "/users?ids={$args.ids}"
                        selection: "items[{ externalId id profile: { {{batchProfileFields}} } }]"
                    )
            }

            type User {
                id: ID!
                externalId: ID!
                profile: Profile
            }

            type Profile {
                name: String
                nickname: String
            }
            """);

    private static SourceSchemaText CreateSelectionSchema(
        string fieldName,
        string returnType,
        string selection)
        => new(
            "crm",
            $$""""
            type Query {
                userById(key: ID!): User
                    @lookup
                    @http(route: "https://crm.example.com/users/{$args.key}", selection: "{ key }")
            }

            interface Node {
                id: ID!
            }

            type User implements Node {
                key: ID!
                id: ID!
                name: String
                address: Address
                {{fieldName}}(key: ID! @require(field: "key")): {{returnType}}
                    @http(
                        route: "https://crm.example.com/users/{$args.key}"
                        selection: """{{selection}}"""
                    )
            }

            type Address {
                city: String
            }
            """");

    private static SourceSchemaText CreateRequirementSchema(string argument)
        => new(
            "crm",
            $$"""
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(
                        source: "crm"
                        route: "/users/{$args.id}"
                        selection: "{ id region tags data address: { city } }"
                    )
            }

            type User {
                id: ID!
                region: String
                tags: [String]
                data: JSON
                address: Address
                orders(userId: ID! @require(field: "id"), {{argument}}): [Order]
                    @http(
                        source: "crm"
                        method: POST
                        route: "/users/{$args.userId}/orders"
                        body: "{ r: $args.r }"
                        selection: "items[{ id }]"
                    )
            }

            type Address {
                city: String
            }

            type Order {
                id: ID!
            }

            scalar JSON
            """);

    private static string? GetProvides(MutableOutputFieldDefinition field)
        => field.Directives.FirstOrDefault("provides")?.Arguments["fields"]
            is HotChocolate.Language.StringValueNode fields
                ? fields.Value
                : null;

    private static ImmutableSortedSet<MutableSchemaDefinition> ParseAndPreprocess(
        SourceSchemaText sourceSchemaText)
    {
        var log = new CompositionLog();
        var schema = new SourceSchemaParser(sourceSchemaText, log).Parse().Value;
        var schemas = ImmutableSortedSet.Create(
            new SchemaByNameComparer<MutableSchemaDefinition>(),
            schema);

        new SourceSchemaPreprocessor(schema, schemas, log).Preprocess();

        Assert.True(log.IsEmpty);

        return schemas;
    }

    private static string Print(MutableSchemaDefinition schema)
    {
        var types = schema.Types
            .Where(t => !FusionBuiltIns.IsBuiltInConnectorType(t)
                && !FusionBuiltIns.IsBuiltInSourceSchemaScalar(t.Name)
                && t is not MutableScalarTypeDefinition { IsSpecScalar: true })
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .Select(t => t.ToString());

        return $"# {schema.Name}\n\n{string.Join("\n\n", types)}";
    }
}
