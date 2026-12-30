using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion;

public sealed class SourceSchemaMergerConnectorTests
{
    [Fact]
    public void Merge_Should_WriteFusionHttpDirectives_When_SchemaHasHttpConnectors()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            schema
                @httpSource(
                    name: "crm"
                    baseUrl: "https://crm.example.com"
                    headers: [{ name: "x-api-key", from: "x-api-key" }]
                    isSuccess: "$response.status->lt(400)"
                    errors: { message: "error.message" }
                ) {
                query: Query
            }

            type Query {
                user(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type User {
                id: ID!
                name: String
                orders(userId: ID! @require(field: "id"), status: String): [Order]
                    @http(
                        source: "crm"
                        method: POST
                        route: "/users/{$args.userId}/orders"
                        body: "{ status: $args.status }"
                        headers: [{ name: "x-tenant", value: "acme" }]
                        queryParams: "{ limit: $(10) }"
                        pathSegments: "v2"
                        isSuccess: "$response.status->eq(200)"
                        errors: { message: "error.title", extensions: "{ code: error.code }" }
                        selection: "items[{ id }]"
                    )
            }

            type Order {
                id: ID!
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas(
            [sourceSchemaText],
            static options => options.Merger.AddFusionDefinitions = true);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        result.Value.ToString().MatchSnapshot(extension: ".graphql");
    }

    [Fact]
    public void Merge_Should_WriteFusionMap_When_FieldHasMap()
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
                user(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
                system: System @map(selection: "{}")
            }

            type System {
                version: String @map(selection: "version")
            }

            type User {
                id: ID!
                name: String
                title: String @map(selection: "profile.title")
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
              @fusion__type(schema: CRM_QUERY_USER_0)
              @fusion__type(schema: CRM_SYSTEM_VERSION_0)
              @fusion__type(schema: CRM_USER_TITLE_0) {
              system: System @fusion__field(schema: CRM_SYSTEM_VERSION_0)
              user(id: ID! @fusion__inputField(schema: CRM_QUERY_USER_0)): User
                @fusion__field(schema: CRM_QUERY_USER_0)
                @fusion__http(
                  schema: CRM_QUERY_USER_0
                  source: "crm"
                  method: "GET"
                  route: "/users/{$args.id}"
                  selection: "{ id name }"
                )
            }

            type System @fusion__type(schema: CRM_SYSTEM_VERSION_0) {
              version: String
                @fusion__field(schema: CRM_SYSTEM_VERSION_0)
                @fusion__map(schema: CRM_SYSTEM_VERSION_0, selection: "version")
            }

            type User
              @fusion__type(schema: CRM_QUERY_USER_0)
              @fusion__type(schema: CRM_USER_TITLE_0)
              @fusion__lookup(
                schema: CRM_QUERY_USER_0
                key: "id"
                field: "user(id: ID!): User"
                map: ["id"]
                path: null
                internal: false
              )
              @fusion__lookup(
                schema: CRM_USER_TITLE_0
                key: "id"
                field: "fusion__lookup_userById(id: ID!): User"
                map: ["id"]
                path: null
                internal: true
              ) {
              id: ID!
                @fusion__field(schema: CRM_QUERY_USER_0)
                @fusion__field(schema: CRM_USER_TITLE_0)
              name: String @fusion__field(schema: CRM_QUERY_USER_0)
              title: String
                @fusion__field(schema: CRM_USER_TITLE_0)
                @fusion__map(schema: CRM_USER_TITLE_0, selection: "profile.title")
            }
            """);
    }

    [Fact]
    public void Merge_Should_WriteBatchArguments_When_BatchLookupIsRewritten()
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
                usersById(ids: [ID!]! @is(field: "id")): [User]
                    @lookup
                    @batch(maxSize: 50)
                    @http(source: "crm", route: "/users?ids={$args.ids}", selection: "items[{ id name }]")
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

            type Query @fusion__type(schema: CRM_QUERY_USERS_BY_ID_0) {
              usersById(ids: [ID!]! @fusion__inputField(schema: CRM_QUERY_USERS_BY_ID_0)): [User]
                @fusion__field(schema: CRM_QUERY_USERS_BY_ID_0)
                @fusion__http(
                  schema: CRM_QUERY_USERS_BY_ID_0
                  source: "crm"
                  method: "GET"
                  route: "/users?ids={$args.ids}"
                  selection: "items[{ id name }]"
                  batchArgument: "ids"
                  batchMaxSize: 50
                  batchKey: "id"
                )
            }

            type User
              @fusion__type(schema: CRM_QUERY_USERS_BY_ID_0)
              @fusion__lookup(
                schema: CRM_QUERY_USERS_BY_ID_0
                key: "id"
                field: "fusion__lookup_usersById(id: ID!): User"
                map: ["id"]
                path: null
                internal: true
              ) {
              id: ID! @fusion__field(schema: CRM_QUERY_USERS_BY_ID_0)
              name: String @fusion__field(schema: CRM_QUERY_USERS_BY_ID_0)
            }
            """);
    }

    [Fact]
    public void Merge_Should_WriteOneHttpSourcePerAuthoredSchema_When_SchemaHasManyConnectors()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            schema
                @httpSource(name: "crm", baseUrl: "https://crm.example.com")
                @httpSource(name: "billing", baseUrl: "https://billing.example.com") {
                query: Query
            }

            type Query {
                me: User @http(source: "crm", route: "/me", selection: "{ id }")
                invoices: [Invoice] @http(source: "billing", route: "/invoices", selection: "items[{ id }]")
            }

            type User {
                id: ID!
            }

            type Invoice {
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
              )
              @fusion__http_source(
                schema: "crm"
                name: "billing"
                baseUrl: "https://billing.example.com"
              ) {
              query: Query
            }

            type Query
              @fusion__type(schema: CRM_QUERY_INVOICES_0)
              @fusion__type(schema: CRM_QUERY_ME_0) {
              invoices: [Invoice]
                @fusion__field(schema: CRM_QUERY_INVOICES_0)
                @fusion__http(
                  schema: CRM_QUERY_INVOICES_0
                  source: "billing"
                  method: "GET"
                  route: "/invoices"
                  selection: "items[{ id }]"
                )
              me: User
                @fusion__field(schema: CRM_QUERY_ME_0)
                @fusion__http(
                  schema: CRM_QUERY_ME_0
                  source: "crm"
                  method: "GET"
                  route: "/me"
                  selection: "{ id }"
                )
            }

            type Invoice @fusion__type(schema: CRM_QUERY_INVOICES_0) {
              id: ID! @fusion__field(schema: CRM_QUERY_INVOICES_0)
            }

            type User @fusion__type(schema: CRM_QUERY_ME_0) {
              id: ID! @fusion__field(schema: CRM_QUERY_ME_0)
            }
            """);
    }

    [Fact]
    public void Merge_Should_WriteFusionHttpOnEntity_When_InternalLookupHasHttp()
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
                me: User @http(source: "crm", route: "/me", selection: "{ id name }")
                userById(id: ID!): User
                    @lookup
                    @internal
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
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
              @fusion__type(schema: CRM_QUERY_ME_0)
              @fusion__type(schema: CRM_QUERY_USER_BY_ID_0) {
              me: User
                @fusion__field(schema: CRM_QUERY_ME_0)
                @fusion__http(
                  schema: CRM_QUERY_ME_0
                  source: "crm"
                  method: "GET"
                  route: "/me"
                  selection: "{ id name }"
                )
            }

            type User
              @fusion__type(schema: CRM_QUERY_ME_0)
              @fusion__type(schema: CRM_QUERY_USER_BY_ID_0)
              @fusion__http(
                schema: CRM_QUERY_USER_BY_ID_0
                source: "crm"
                method: "GET"
                route: "/users/{$args.id}"
                selection: "{ id name }"
              )
              @fusion__lookup(
                schema: CRM_QUERY_USER_BY_ID_0
                key: "id"
                field: "userById(id: ID!): User"
                map: ["id"]
                path: null
                internal: true
              ) {
              id: ID!
                @fusion__field(schema: CRM_QUERY_ME_0)
                @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
              name: String
                @fusion__field(schema: CRM_QUERY_ME_0)
                @fusion__field(schema: CRM_QUERY_USER_BY_ID_0)
            }
            """);
    }

    [Fact]
    public void Merge_Should_WriteFusionHttpOnEntity_When_InternalBatchLookupHasHttp()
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
                me: User @http(source: "crm", route: "/me", selection: "{ id name }")
                usersById(ids: [ID!]! @is(field: "id")): [User]
                    @lookup
                    @batch(maxSize: 50)
                    @internal
                    @http(source: "crm", route: "/users?ids={$args.ids}", selection: "items[{ id name }]")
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
              @fusion__type(schema: CRM_QUERY_ME_0)
              @fusion__type(schema: CRM_QUERY_USERS_BY_ID_0) {
              me: User
                @fusion__field(schema: CRM_QUERY_ME_0)
                @fusion__http(
                  schema: CRM_QUERY_ME_0
                  source: "crm"
                  method: "GET"
                  route: "/me"
                  selection: "{ id name }"
                )
            }

            type User
              @fusion__type(schema: CRM_QUERY_ME_0)
              @fusion__type(schema: CRM_QUERY_USERS_BY_ID_0)
              @fusion__http(
                schema: CRM_QUERY_USERS_BY_ID_0
                source: "crm"
                method: "GET"
                route: "/users?ids={$args.ids}"
                selection: "items[{ id name }]"
                batchArgument: "ids"
                batchMaxSize: 50
                batchKey: "id"
              )
              @fusion__lookup(
                schema: CRM_QUERY_USERS_BY_ID_0
                key: "id"
                field: "fusion__lookup_usersById(id: ID!): User"
                map: ["id"]
                path: null
                internal: true
              ) {
              id: ID!
                @fusion__field(schema: CRM_QUERY_ME_0)
                @fusion__field(schema: CRM_QUERY_USERS_BY_ID_0)
              name: String
                @fusion__field(schema: CRM_QUERY_ME_0)
                @fusion__field(schema: CRM_QUERY_USERS_BY_ID_0)
            }
            """);
    }

    [Fact]
    public void Merge_Should_WriteCoordinatePerConnector_When_FieldHasRepeatedConnectors()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "catalog",
            // lang=graphql
            """
            schema @httpSource(name: "catalog", baseUrl: "https://catalog.example.com") {
                query: Query
            }

            type Query {
                productById(id: ID!): Product
                    @lookup
                    @http(
                        source: "catalog"
                        route: "/products/{$args.id}"
                        selection: "{ id name }")
                    @http(
                        source: "catalog"
                        route: "/legacy/products/{$args.id}"
                        selection: "{ id }")
            }

            type Product {
                id: ID!
                name: String
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas(
            [sourceSchemaText],
            static options => options.Merger.AddFusionDefinitions = true);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        Assert.Equal(
            [
                "name: \"catalog_Query_productById_0\", kind: \"Http\", origin: \"catalog\", "
                + "coordinate: \"Query.productById#0\"",
                "name: \"catalog_Query_productById_1\", kind: \"Http\", origin: \"catalog\", "
                + "coordinate: \"Query.productById#1\""
            ],
            ReadSchemaMetadata(
                result.Value,
                "CATALOG_QUERY_PRODUCT_BY_ID_0",
                "CATALOG_QUERY_PRODUCT_BY_ID_1"));
    }

    [Fact]
    public void Merge_Should_NotDeclareConnectorArguments_When_SchemaHasNoConnectors()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "products",
            // lang=graphql
            """
            type Query {
                productById(id: ID!): Product @lookup
            }

            type Product {
                id: ID!
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas(
            [sourceSchemaText],
            static options => options.Merger.AddFusionDefinitions = true);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        Assert.Equal(
            ["name", "kind", "allowNonResolvableInterfaceObjects"],
            result.Value.DirectiveDefinitions["fusion__schema_metadata"]
                .Arguments
                .AsEnumerable()
                .Select(static t => t.Name));
    }

    private static string[] ReadSchemaMetadata(
        MutableSchemaDefinition mergedSchema,
        params string[] valueNames)
    {
        var schemaEnum = Assert.IsType<MutableEnumTypeDefinition>(
            mergedSchema.Types["fusion__Schema"],
            exactMatch: false);

        return
        [
            .. valueNames.Select(
                name => string.Join(
                    ", ",
                    schemaEnum.Values[name]
                        .Directives
                        .FirstOrDefault("fusion__schema_metadata")!
                        .Arguments
                        .Select(static t => $"{t.Name}: {t.Value}")))
        ];
    }
}
