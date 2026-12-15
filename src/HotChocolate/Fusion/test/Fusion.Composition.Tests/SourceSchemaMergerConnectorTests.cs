using HotChocolate.Language;
using DirectiveNames = HotChocolate.Fusion.WellKnownDirectiveNames;
using TypeNames = HotChocolate.Fusion.WellKnownTypeNames;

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
                    isSuccess: "status < 400"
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
                        queryParams: "limit=10"
                        pathSegments: "v2"
                        isSuccess: "status = 200"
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
        var definitions = result.Value.ToSyntaxNode().Definitions
            .Where(definition => definition switch
            {
                SchemaDefinitionNode or ObjectTypeDefinitionNode => true,
                InputObjectTypeDefinitionNode input => input.Name.Value is
                    TypeNames.FusionConnectorErrors or TypeNames.FusionConnectorRequirement
                    or TypeNames.FusionHttpHeader,
                EnumTypeDefinitionNode enumType => enumType.Name.Value is TypeNames.FusionSchema,
                DirectiveDefinitionNode directive => directive.Name.Value is
                    DirectiveNames.FusionHttp or DirectiveNames.FusionHttpSource or DirectiveNames.FusionMap
                    or DirectiveNames.FusionSchemaMetadata,
                _ => false
            })
            .Select(definition => definition is EnumTypeDefinitionNode enumType
                ? enumType.WithDescription(null)
                : definition)
            .ToArray();
        new DocumentNode(definitions).ToString().MatchSnapshot(extension: ".graphql");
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
}
