using System.Collections.Immutable;
using HotChocolate.Features;
using HotChocolate.Fusion.Comparers;
using HotChocolate.Fusion.Logging;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Connectors;

public sealed class ConnectorBatchLookupTests
{
    [Fact]
    public void BatchLookup_Should_ComposeAsSingleEntityLookup()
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
    public void BatchLookup_Should_Compose_When_AnotherConnectorRequiresKeyOfBatchLookup()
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
                    @batch
                    @internal
                    @http(source: "crm", route: "/users?ids={$args.ids}", selection: "items[{ id name }]")
                me: User @http(source: "crm", route: "/me", selection: "{ id }")
            }

            type User {
                id: ID!
                name: String
                orders(userId: ID! @require(field: "id")): [Order]
                    @http(source: "crm", route: "/users/{$args.userId}/orders", selection: "items[{ id }]")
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
              @fusion__type(schema: CRM_QUERY_ME_0)
              @fusion__type(schema: CRM_QUERY_USERS_BY_ID_0)
              @fusion__type(schema: CRM_USER_ORDERS_0) {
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

            type Order @fusion__type(schema: CRM_USER_ORDERS_0) {
              id: ID! @fusion__field(schema: CRM_USER_ORDERS_0)
            }

            type User
              @fusion__type(schema: CRM_QUERY_ME_0)
              @fusion__type(schema: CRM_QUERY_USERS_BY_ID_0)
              @fusion__type(schema: CRM_USER_ORDERS_0)
              @fusion__http(
                schema: CRM_QUERY_USERS_BY_ID_0
                source: "crm"
                method: "GET"
                route: "/users?ids={$args.ids}"
                selection: "items[{ id name }]"
                batchArgument: "ids"
                batchKey: "id"
              )
              @fusion__lookup(
                schema: CRM_QUERY_USERS_BY_ID_0
                key: "id"
                field: "fusion__lookup_usersById(id: ID!): User"
                map: ["id"]
                path: null
                internal: true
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
                @fusion__field(schema: CRM_QUERY_ME_0)
                @fusion__field(schema: CRM_QUERY_USERS_BY_ID_0)
                @fusion__field(schema: CRM_USER_ORDERS_0)
              name: String @fusion__field(schema: CRM_QUERY_USERS_BY_ID_0)
              orders: [Order]
                @fusion__field(schema: CRM_USER_ORDERS_0)
                @fusion__http(
                  schema: CRM_USER_ORDERS_0
                  source: "crm"
                  method: "GET"
                  route: "/users/{$args.userId}/orders"
                  selection: "items[{ id }]"
                  requirements: [{ argument: "userId", map: "id" }]
                )
            }
            """);
    }

    [Fact]
    public void BatchLookup_Should_KeepPlainFieldAndAddLookup_When_FieldIsPublic()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                type Query {
                    usersById(ids: [ID!]! @is(field: "id")): [User]
                        @lookup
                        @batch(maxSize: 50)
                        @http(route: "/users?ids={$args.ids}", selection: "items[{ id name }]")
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
        var generatedSchema = Assert.Single(result.Value);
        Print(generatedSchema).MatchInlineSnapshot(
            """
            # crm_Query_usersById_0

            type Query {
              usersById(ids: [ID!]!): [User]
                @http(route: "/users?ids={$args.ids}", selection: "items[{ id name }]")
              fusion__lookup_usersById(id: ID! @is(field: "id")): User @internal @lookup
            }

            type User @key(fields: "id") {
              id: ID!
              name: String
            }
            """);
    }

    [Fact]
    public void BatchLookup_Should_DropAuthoredField_When_FieldIsInternal()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                type Query {
                    usersById(ids: [ID!]! @is(field: "id")): [User]
                        @lookup
                        @batch
                        @internal
                        @http(route: "/users?ids={$args.ids}", selection: "items[{ id name }]")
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
        var generatedSchema = Assert.Single(result.Value);
        Print(generatedSchema).MatchInlineSnapshot(
            """
            # crm_Query_usersById_0

            type Query {
              fusion__lookup_usersById(id: ID! @is(field: "id")): User
                @internal
                @lookup
                @http(route: "/users?ids={$args.ids}", selection: "items[{ id name }]")
            }

            type User @key(fields: "id") {
              id: ID!
              name: String
            }
            """);
    }

    [Fact]
    public void BatchLookup_Should_RecordBatchFacts_When_FieldHasMaxSize()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                type Query {
                    usersById(ids: [ID!]! @is(field: "id")): [User]
                        @lookup
                        @batch(maxSize: 50)
                        @http(route: "/users?ids={$args.ids}", selection: "items[{ id name }]")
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
        var batch = Assert.Single(result.Value).Features.GetRequired<ConnectorBatchMetadata>();
        Assert.Equal("ids", batch.ArgumentName);
        Assert.Equal(50, batch.MaxSize);
        Assert.Equal("id", batch.KeyFieldSelection);
    }

    [Fact]
    public void BatchLookup_Should_RecordNoMaxSize_When_BatchSetsNone()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                type Query {
                    usersById(ids: [ID!]! @is(field: "id")): [User]
                        @lookup
                        @batch
                        @http(route: "/users?ids={$args.ids}", selection: "items[{ id name }]")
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
        var batch = Assert.Single(result.Value).Features.GetRequired<ConnectorBatchMetadata>();
        Assert.Null(batch.MaxSize);
    }

    [Fact]
    public void BatchLookup_Should_MapKeyPerElement_When_KeyIsComposite()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                type Query {
                    usersByKey(keys: [UserKey!]! @is(field: "{ id region }")): [User!]!
                        @lookup
                        @batch(maxSize: 20)
                        @internal
                        @http(route: "/users/search", selection: "items[{ id region name }]")
                }

                type User {
                    id: ID!
                    region: String!
                    name: String
                }

                input UserKey {
                    id: ID!
                    region: String!
                }
                """));

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        var generatedSchema = Assert.Single(result.Value);
        Print(generatedSchema).MatchInlineSnapshot(
            """
            # crm_Query_usersByKey_0

            type Query {
              fusion__lookup_usersByKey(keys: UserKey! @is(field: "{ id region }")): User
                @internal
                @lookup
                @http(route: "/users/search", selection: "items[{ id region name }]")
            }

            type User @key(fields: "id region") {
              id: ID!
              region: String!
              name: String
            }

            input UserKey {
              id: ID!
              region: String!
            }
            """);
        Assert.Equal(
            "{ id region }",
            generatedSchema.Features.GetRequired<ConnectorBatchMetadata>().KeyFieldSelection);
    }

    [Fact]
    public void BatchLookup_Should_Compose_When_KeyIsComposite()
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
                usersByKey(keys: [UserKey!]! @is(field: "{ id region }")): [User]
                    @lookup
                    @batch(maxSize: 20)
                    @http(source: "crm", route: "/users/search", selection: "items[{ id region name }]")
            }

            type User {
                id: ID!
                region: String!
                name: String
            }

            input UserKey {
                id: ID!
                region: String!
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
    }

    [Theory]
    [InlineData("2147483648")]
    [InlineData("-2147483649")]
    [InlineData("9223372036854775808")]
    [InlineData("1.5")]
    [InlineData("\"50\"")]
    [InlineData("true")]
    [InlineData("FIFTY")]
    [InlineData("[50]")]
    [InlineData("{ value: 50 }")]
    public void BatchLookup_Should_RejectMalformedMaxSize(string literal)
    {
        // arrange
        var sourceSchemaText = CreateInvalidBatchSchema(
            $"@lookup @batch(maxSize: {literal})",
            "ids: [ID!]! @is(field: \"id\")",
            "[User]");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(result.IsFailure, $"Expected @batch(maxSize: {literal}) to fail composition.");
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.BatchMaxSizeInvalid, entry.Code);
        Assert.Equal((LogSeverity.Error, "Query.usersById"), (entry.Severity, entry.Coordinate?.ToString()));
        Assert.Equal(
            "The argument 'maxSize' on '@batch' at 'Query.usersById' in schema 'crm' has an invalid value.",
            entry.Message);
    }

    [Theory]
    [InlineData("@batch", null)]
    [InlineData("@batch(maxSize: null)", null)]
    [InlineData("@batch(maxSize: 1)", 1)]
    [InlineData("@batch(maxSize: 50)", 50)]
    [InlineData("@batch(maxSize: 2147483647)", int.MaxValue)]
    public void BatchLookup_Should_RecordMaxSize_When_NullableIntIsValid(string directive, int? expected)
    {
        // arrange
        var sourceSchemaText = CreateInvalidBatchSchema(
            $"@lookup {directive}",
            "ids: [ID!]! @is(field: \"id\")",
            "[User]");
        var schemas = ParseAndPreprocess(sourceSchemaText);

        // act
        var result = ConnectorSchemaSplitter.Split(schemas, new CompositionLog());

        // assert
        Assert.True(result.IsSuccess);
        var batch = Assert.Single(result.Value).Features.GetRequired<ConnectorBatchMetadata>();
        Assert.Equal(("ids", expected, "id"), (batch.ArgumentName, batch.MaxSize, batch.KeyFieldSelection));
    }

    [Fact]
    public void BatchLookup_Should_Fail_When_MalformedMaxSizeHasAValidSibling()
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
                    @batch(maxSize: "50")
                    @http(source: "crm", route: "/users", selection: "items[{ id }]")
                accountsById(ids: [ID!]! @is(field: "id")): [Account]
                    @lookup
                    @batch(maxSize: 50)
                    @http(source: "crm", route: "/accounts", selection: "items[{ id }]")
            }

            type User {
                id: ID!
            }

            type Account {
                id: ID!
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(result.IsFailure);
        Assert.Single(log).ToString().MatchInlineSnapshot(
            """
            {
              "message": "The argument 'maxSize' on '@batch' at 'Query.usersById' in schema 'crm' has an invalid value.",
              "code": "BATCH_MAX_SIZE_INVALID",
              "severity": "Error",
              "coordinate": "Query.usersById",
              "member": "usersById",
              "schema": "crm",
              "extensions": {}
            }
            """);
    }

    [Fact]
    public void BatchLookup_Should_Fail_When_MaxSizeIsZero()
    {
        // arrange
        var sourceSchemaText = CreateInvalidBatchSchema("@lookup @batch(maxSize: 0)", "ids: [ID!]!", "[User]");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.BatchMaxSizeInvalid, entry.Code);
        Assert.Equal(
            "The @batch maxSize on 'Query.usersById' in schema 'crm' must be greater than zero.",
            entry.Message);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("-2147483648")]
    public void BatchLookup_Should_Fail_When_MaxSizeIsNegative(string literal)
    {
        // arrange
        var sourceSchemaText = CreateInvalidBatchSchema($"@lookup @batch(maxSize: {literal})", "ids: [ID!]!", "[User]");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.BatchMaxSizeInvalid, entry.Code);
        Assert.Equal(
            "The @batch maxSize on 'Query.usersById' in schema 'crm' must be greater than zero.",
            entry.Message);
    }

    [Fact]
    public void BatchLookup_Should_Fail_When_FieldIsNotLookup()
    {
        // arrange
        var sourceSchemaText = CreateInvalidBatchSchema("@batch", "ids: [ID!]!", "[User]");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.BatchLookupMissing, entry.Code);
        Assert.Equal(
            "The @batch on 'Query.usersById' in schema 'crm' requires the field to be a @lookup.",
            entry.Message);
    }

    [Fact]
    public void BatchLookup_Should_Fail_When_ArgumentIsNotList()
    {
        // arrange
        var sourceSchemaText = CreateInvalidBatchSchema("@lookup @batch", "id: ID!", "[User]");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.BatchArgumentNotList, entry.Code);
        Assert.Equal(
            "The @batch on 'Query.usersById' in schema 'crm' requires exactly one argument of a list type.",
            entry.Message);
    }

    [Fact]
    public void BatchLookup_Should_Fail_When_ResultIsNotList()
    {
        // arrange
        var sourceSchemaText = CreateInvalidBatchSchema("@lookup @batch", "ids: [ID!]!", "User");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.BatchResultNotList, entry.Code);
        Assert.Equal(
            "The @batch on 'Query.usersById' in schema 'crm' requires the field to return a list.",
            entry.Message);
    }

    [Theory]
    [InlineData("@batch")]
    [InlineData("@batch(maxSize: null)")]
    [InlineData("@batch(maxSize: 50)")]
    public void BatchLookup_Should_Fail_When_ListArgumentHasNoKeyMapping(string directive)
    {
        // arrange
        var sourceSchemaText = CreateInvalidBatchSchema($"@lookup {directive}", "ids: [ID!]!", "[User]");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorBatchKeyMissing, entry.Code);
        Assert.Equal(
            "The @batch lookup 'Query.usersById' in schema 'crm' must map its list argument 'ids' to a key with @is.",
            entry.Message);
    }

    [Theory]
    [InlineData("@batch")]
    [InlineData("@batch(maxSize: null)")]
    [InlineData("@batch(maxSize: 50)")]
    public void BatchLookup_Should_Fail_When_FieldHasOtherArguments(string directive)
    {
        // arrange
        var sourceSchemaText = CreateInvalidBatchSchema(
            $"@lookup {directive}",
            "tenant: ID!, ids: [ID!]! @is(field: \"id\")",
            "[User]");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorBatchArgumentsInvalid, entry.Code);
        Assert.Equal(
            "The @batch lookup 'Query.usersById' in schema 'crm' can only declare its key list argument. "
            + "Read other values from $context.",
            entry.Message);
    }

    [Fact]
    public void BatchLookup_Should_ReportInvalidMaxSize_When_MaxSizeIsMalformedAndFieldHasOtherArguments()
    {
        // arrange
        var sourceSchemaText = CreateInvalidBatchSchema(
            "@lookup @batch(maxSize: 2147483648)",
            "tenant: ID!, ids: [ID!]! @is(field: \"id\")",
            "[User]");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.BatchMaxSizeInvalid, entry.Code);
        Assert.Equal(
            "The argument 'maxSize' on '@batch' at 'Query.usersById' in schema 'crm' has an invalid value.",
            entry.Message);
    }

    [Theory]
    [InlineData("@batch")]
    [InlineData("@batch(maxSize: null)")]
    [InlineData("@batch(maxSize: 50)")]
    public void BatchLookup_Should_Compose_When_ListArgumentHasNoIsAndNamesKeyField(string directive)
    {
        // arrange
        var sourceSchemaText = CreateInvalidBatchSchema($"@lookup {directive}", "id: [ID!]!", "[User]");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void BatchLookup_Should_Fail_When_SchemaIsNotConnectorSchema()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "crm",
            // lang=graphql
            """
            type Query {
                usersById(ids: [ID!]! @is(field: "id")): [User] @lookup @batch
            }

            type User {
                id: ID!
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([sourceSchemaText]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.BatchNotInConnectorSchema, entry.Code);
        Assert.Equal(
            "The @batch on 'Query.usersById' in schema 'crm' is only supported in connector schemas.",
            entry.Message);
    }

    private static SourceSchemaText CreateInvalidBatchSchema(
        string fieldDirectives,
        string arguments,
        string resultType)
        => new(
            "crm",
            // lang=graphql
            $$"""
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                usersById({{arguments}}): {{resultType}}
                    {{fieldDirectives}}
                    @http(source: "crm", route: "/users", selection: "items[{ id }]")
            }

            type User {
                id: ID!
            }
            """);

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
