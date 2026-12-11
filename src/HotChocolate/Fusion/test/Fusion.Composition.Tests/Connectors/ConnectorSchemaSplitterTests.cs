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
              id: ID!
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
              id: ID! @external
              orders(userId: ID! @require(field: "id")): [Order]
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
                    @http(route: "/users?email={$args.address}", selection: "{ email }")
            }

            type User {
                email: String!
                avatar: String @http(route: "/avatar", selection: "url")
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
                    @http(route: "/products/{$args.id}", selection: "{ id name }")
                    @http(route: "/legacy/products/{$args.id}", selection: "{ id }")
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
            schema {
              query: Query
            }

            type Query
              @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
              @fusion__type(schema: CRM_USER_ORDERS_0) {
              userById(id: ID! @fusion__inputField(schema: CRM_QUERY_USER_BY_ID_0)): User
                @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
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
              id: ID! @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
              name: String @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
              orders: [Order]
                @fusion__field(schema: CRM_USER_ORDERS_0)
                @fusion__requires(
                  schema: CRM_USER_ORDERS_0
                  requirements: "id"
                  field: "orders(userId: ID!): [Order]"
                  map: ["id"]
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
              Unable to satisfy the requirement '{ b }' on field 'CRM_USER_A_0:User.a<String>'.
                Unable to satisfy the requirement 'b'.
                  Unable to access the required field 'User.b' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
                    Unable to satisfy the requirement '{ a }' on field 'CRM_USER_B_0:User.b<String>'.
                      Unable to satisfy the requirement 'a'.
                        Unable to access the required field 'User.a' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
                          Unable to satisfy the requirement '{ b }' on field 'CRM_USER_A_0:User.a<String>'.
                            Unable to satisfy the requirement 'b'.
                              Unable to access the required field 'User.b' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
                                Cycle detected in requirement: CRM_USER_B_0:User.b<String> -> CRM_USER_A_0:User.a<String> -> CRM_USER_B_0:User.b<String>.
            """,
            """
            UNSATISFIABLE_QUERY_PATH: Unable to access the field 'User.b' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
              Unable to satisfy the requirement '{ a }' on field 'CRM_USER_B_0:User.b<String>'.
                Unable to satisfy the requirement 'a'.
                  Unable to access the required field 'User.a' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
                    Unable to satisfy the requirement '{ b }' on field 'CRM_USER_A_0:User.a<String>'.
                      Unable to satisfy the requirement 'b'.
                        Unable to access the required field 'User.b' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
                          Unable to satisfy the requirement '{ a }' on field 'CRM_USER_B_0:User.b<String>'.
                            Unable to satisfy the requirement 'a'.
                              Unable to access the required field 'User.a' on path 'CRM_QUERY_USER_BY_ID_0:Query.userById<User>'.
                                Cycle detected in requirement: CRM_USER_A_0:User.a<String> -> CRM_USER_B_0:User.b<String> -> CRM_USER_A_0:User.a<String>.
            """
        ]);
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
                    @http(
                        source: "crm"
                        route: "/users/{$args.id}"
                        selection: "{ id name managerId }"
                    )
            }

            type User {
                id: ID!
                name: String
                managerId: ID
                manager(managerId: ID @require(field: "managerId")): User
                    @http(
                        source: "crm"
                        route: "/users/{$args.managerId}"
                        selection: "{ id name managerId }"
                    )
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        result.Value.ToString().MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query
              @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
              @fusion__type(schema: CRM_USER_MANAGER_0) {
              userById(id: ID! @fusion__inputField(schema: CRM_QUERY_USER_BY_ID_0)): User
                @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            }

            type User
              @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
              @fusion__type(schema: CRM_USER_MANAGER_0)
              @fusion__lookup(
                schema: CRM_QUERY_USER_BY_ID_0
                key: "id"
                field: "userById(id: ID!): User"
                map: ["id"]
                path: null
                internal: false
              )
              @fusion__lookup(
                schema: CRM_USER_MANAGER_0
                key: "managerId"
                field: "fusion__lookup_userByManagerId(managerId: ID): User"
                map: ["managerId"]
                path: null
                internal: true
              ) {
              id: ID!
                @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
                @fusion__field(schema: CRM_USER_MANAGER_0)
              manager: User
                @fusion__field(schema: CRM_USER_MANAGER_0)
                @fusion__requires(
                  schema: CRM_USER_MANAGER_0
                  requirements: "managerId"
                  field: "manager(managerId: ID): User"
                  map: ["managerId"]
                )
              managerId: ID @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
              name: String
                @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
                @fusion__field(schema: CRM_USER_MANAGER_0)
            }
            """);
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
