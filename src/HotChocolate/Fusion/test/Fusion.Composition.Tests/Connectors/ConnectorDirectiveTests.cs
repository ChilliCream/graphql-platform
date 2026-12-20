using System.Collections.Immutable;
using HotChocolate.Fusion.ApolloFederation;
using HotChocolate.Fusion.Comparers;
using HotChocolate.Fusion.Definitions;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Options;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Connectors;

public sealed class ConnectorDirectiveTests
{
    [Fact]
    public void Compose_Should_ReportInvalidSyntax_When_GeneratedSchemaKeepsExtendedRequirement()
    {
        // arrange
        var schema = new SourceSchemaText(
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
                    city: String @require(field: "address.city->first()")
                ): Float
                    @http(route: "https://api.example.com/users/{$args.userId}/shipping/{$args.city}", selection: "price")
            }

            type Address {
                city: String
                street: String
            }
            """);
        var compositionLog = new CompositionLog();
        var composer = new SchemaComposer([schema], new SchemaComposerOptions(), compositionLog);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(compositionLog);
        Assert.Equal("REQUIRE_INVALID_SYNTAX", entry.Code);
        Assert.Equal(
            "The @require directive on argument 'User.shipping(city:)' in schema 'crm_User_shipping_0' contains invalid syntax in the 'field' argument.",
            entry.Message);
    }

    [Fact]
    public void Parse_ConnectorSchema_Should_AcceptNativeDirectives()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "Rest",
            // lang=graphql
            """
            schema @httpSource(
                name: "api"
                baseUrl: "https://api.example.com"
                headers: [{ name: "Accept", value: "application/json" }]
                pathSegments: "v1"
                queryParams: "key=abc"
                isSuccess: "$status == 200"
                errors: { message: "$.error", extensions: "$.details" }
            ) {
                query: Query
            }

            type Query {
                products: [Product!]!
                    @http(
                        source: "api"
                        method: POST
                        route: "/products"
                        headers: [{ name: "X-Id", from: "Id" }]
                        body: "{ filter: $args.filter }"
                        queryParams: "limit=10"
                        pathSegments: "list"
                        selection: "$.items"
                        isSuccess: "$status == 200"
                        errors: { message: "$.error" }
                    )
                    @batch(maxSize: 50)
            }

            type Product {
                id: ID!
                title: String! @map(selection: "$.name")
            }
            """);
        var compositionLog = new CompositionLog();

        // act
        var schema = ParseAndPreprocess(sourceSchemaText, compositionLog);

        // assert
        Assert.True(compositionLog.IsEmpty);
        Assert.Equal("Http", schema.Features.Get<ConnectorKindMetadata>()?.Kind);
    }

    [Theory]
    [InlineData("""schema @httpSource(name: "api", baseUrl: "https://example.com") { query: Query } type Query { a: String }""")]
    [InlineData("""type Query { a: String @http(route: "/a", selection: "$") }""")]
    [InlineData("""type Query { a: String @map(selection: "$.a") }""")]
    [InlineData("""type Query { a: A } interface A { b: String @map(selection: "$.b") }""")]
    public void Preprocess_Should_StampHttpKind_When_ConnectorDirectiveIsApplied(string sdl)
    {
        // arrange
        var compositionLog = new CompositionLog();

        // act
        var schema = ParseAndPreprocess(new SourceSchemaText("Rest", sdl), compositionLog);

        // assert
        Assert.True(compositionLog.IsEmpty);
        Assert.Equal("Http", schema.Features.Get<ConnectorKindMetadata>()?.Kind);
    }

    [Fact]
    public void Preprocess_Should_NotStampKind_When_NoConnectorDirectiveIsApplied()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "Products",
            // lang=graphql
            """
            type Query {
                products: [String!]! @batch(maxSize: 10)
            }
            """);
        var compositionLog = new CompositionLog();

        // act
        var schema = ParseAndPreprocess(sourceSchemaText, compositionLog);

        // assert
        Assert.True(compositionLog.IsEmpty);
        Assert.Null(schema.Features.Get<ConnectorKindMetadata>());
    }

    [Fact]
    public void Parse_Should_KeepDeclaredType_When_SchemaWithoutConnectorsDeclaresHttpMethod()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "Products",
            // lang=graphql
            """
            type Query {
                a: HttpMethod
            }

            enum HttpMethod {
                GET
                HEAD
            }
            """);
        var compositionLog = new CompositionLog();

        // act
        var schema = new SourceSchemaParser(sourceSchemaText, compositionLog).Parse().Value;

        // assert
        Assert.True(compositionLog.IsEmpty);
        var method = Assert.IsType<MutableEnumTypeDefinition>(schema.Types["HttpMethod"], exactMatch: false);
        Assert.Equal(["GET", "HEAD"], method.Values.AsEnumerable().Select(v => v.Name));
    }

    [Theory]
    [InlineData("HttpMethod", "enum HttpMethod { GET }")]
    [InlineData("HttpHeaderInput", "input HttpHeaderInput { key: String! }")]
    [InlineData("ConnectorErrorsInput", "type ConnectorErrorsInput { x: String }")]
    public void Parse_Should_Fail_When_ConnectorSchemaDeclaresReservedTypeName(string name, string declaration)
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "Rest",
            $$"""
            type Query {
                a: String @http(route: "/a", selection: "$")
            }

            {{declaration}}
            """);
        var compositionLog = new CompositionLog();

        // act
        var result = new SourceSchemaParser(sourceSchemaText, compositionLog).Parse();

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(compositionLog);
        Assert.Equal("CONNECTOR_TYPE_NAME_RESERVED", entry.Code);
        Assert.Equal($"The type name '{name}' is reserved in schema 'Rest' because it uses connectors.", entry.Message);
    }

    [Fact]
    public void Parse_Should_Fail_When_ConnectorSchemaDeclaresHttpMethod()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "Rest",
            // lang=graphql
            """
            type Query {
                a: HttpMethod @http(route: "/a", selection: "$")
            }

            enum HttpMethod {
                GET
                HEAD
            }
            """);
        var compositionLog = new CompositionLog();

        // act
        var result = new SourceSchemaParser(sourceSchemaText, compositionLog).Parse();

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(compositionLog);
        Assert.Equal("CONNECTOR_TYPE_NAME_RESERVED", entry.Code);
        Assert.Equal(
            "The type name 'HttpMethod' is reserved in schema 'Rest' because it uses connectors.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_Succeed_When_OtherSchemaDeclaresHttpMethodEnum()
    {
        // arrange
        SourceSchemaText[] schemas =
        [
            new SourceSchemaText(
                "Rest",
                // lang=graphql
                """
                schema @httpSource(name: "api", baseUrl: "https://example.com") {
                    query: Query
                }

                type Query {
                    a: String @http(route: "https://api.example.com/a", method: POST, selection: "$")
                }
                """),
            new SourceSchemaText(
                "Other",
                // lang=graphql
                """
                type Query {
                    b: HttpMethod
                }

                enum HttpMethod {
                    GET
                    HEAD
                }
                """)
        ];

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas(schemas);

        // assert
        Assert.True(result.IsSuccess);
        Assert.True(log.IsEmpty);
        var method = Assert.IsType<MutableEnumTypeDefinition>(result.Value.Types["HttpMethod"], exactMatch: false);
        Assert.Equal(["GET", "HEAD"], method.Values.AsEnumerable().Select(v => v.Name));
    }

    [Fact]
    public void Compose_Should_Succeed_When_OtherSchemaDeclaresHttpHeaderInputAndConnectorErrorsInput()
    {
        // arrange
        SourceSchemaText[] schemas =
        [
            new SourceSchemaText(
                "Rest",
                // lang=graphql
                """
                schema @httpSource(name: "api", baseUrl: "https://example.com") {
                    query: Query
                }

                type Query {
                    a: String @http(route: "https://api.example.com/a", selection: "$")
                }
                """),
            new SourceSchemaText(
                "Other",
                // lang=graphql
                """
                type Query {
                    b(h: HttpHeaderInput, e: ConnectorErrorsInput): String
                }

                input HttpHeaderInput {
                    key: String!
                }

                input ConnectorErrorsInput {
                    code: Int!
                }
                """)
        ];

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas(schemas);

        // assert
        Assert.True(result.IsSuccess);
        Assert.True(log.IsEmpty);
        var header = Assert.IsType<MutableInputObjectTypeDefinition>(
            result.Value.Types["HttpHeaderInput"],
            exactMatch: false);
        Assert.Equal(["key"], header.Fields.AsEnumerable().Select(f => f.Name));
    }

    [Fact]
    public void Compose_Should_NotKeepConnectorTypes_When_UnreferencedDefinitionsAreKept()
    {
        // arrange
        SourceSchemaText[] schemas =
        [
            new SourceSchemaText(
                "Rest",
                // lang=graphql
                """
                schema @httpSource(name: "api", baseUrl: "https://example.com") {
                    query: Query
                }

                type Query {
                    a: String @http(route: "https://api.example.com/a", selection: "$")
                }
                """),
            new SourceSchemaText(
                "Other",
                // lang=graphql
                """
                type Query {
                    b: HttpMethod
                }

                enum HttpMethod {
                    GET
                    HEAD
                }
                """)
        ];

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas(
            schemas,
            o => o.Merger.RemoveUnreferencedDefinitions = false);

        // assert
        Assert.True(result.IsSuccess);
        Assert.True(log.IsEmpty);
        Assert.False(result.Value.Types.ContainsName("HttpHeaderInput"));
        Assert.False(result.Value.Types.ContainsName("ConnectorErrorsInput"));
    }

    [Fact]
    public void Parse_Should_KeepUserMapDirective_When_SignatureDiffers()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "Products",
            // lang=graphql
            """
            directive @map(from: String, to: String) on FIELD_DEFINITION | OBJECT

            type Query {
                a: String @map(from: "x", to: "y")
            }
            """);
        var compositionLog = new CompositionLog();

        // act
        var schema = ParseAndPreprocess(sourceSchemaText, compositionLog);

        // assert
        Assert.True(compositionLog.IsEmpty);
        Assert.Null(schema.Features.Get<ConnectorKindMetadata>());
        schema.DirectiveDefinitions["map"].ToString().MatchInlineSnapshot(
            """
            directive @map(from: String, to: String) on OBJECT | FIELD_DEFINITION
            """);
    }

    [Fact]
    public void Parse_Should_KeepUserBatchDirective_When_SignatureDiffers()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "Products",
            // lang=graphql
            """
            directive @batch(size: Int!) on FIELD_DEFINITION

            type Query {
                a: String @batch(size: 10)
            }
            """);
        var compositionLog = new CompositionLog();

        // act
        var schema = new SourceSchemaParser(sourceSchemaText, compositionLog).Parse().Value;

        // assert
        Assert.True(compositionLog.IsEmpty);
        schema.DirectiveDefinitions["batch"].ToString().MatchInlineSnapshot(
            """
            directive @batch(size: Int!) on FIELD_DEFINITION
            """);
    }

    [Fact]
    public void Parse_Should_KeepUserMapDirective_When_OnlyRepeatableDiffers()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "Rest",
            // lang=graphql
            """
            directive @map(selection: String!) repeatable on FIELD_DEFINITION

            type Query {
                a: String @map(selection: "$.a")
            }
            """);
        var compositionLog = new CompositionLog();

        // act
        var schema = ParseAndPreprocess(sourceSchemaText, compositionLog);

        // assert
        Assert.True(compositionLog.IsEmpty);
        Assert.Null(schema.Features.Get<ConnectorKindMetadata>());
        schema.DirectiveDefinitions["map"].ToString().MatchInlineSnapshot(
            """
            directive @map(selection: String!) repeatable on FIELD_DEFINITION
            """);
    }

    [Fact]
    public void Parse_Should_TreatIdenticalMapDeclarationAsBuiltIn_When_SchemaDeclaresIt()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "Rest",
            // lang=graphql
            """
            directive @map(selection: String!) on FIELD_DEFINITION

            type Query {
                a: String @map(selection: "$.a")
            }
            """);
        var compositionLog = new CompositionLog();

        // act
        var schema = ParseAndPreprocess(sourceSchemaText, compositionLog);

        // assert
        Assert.True(compositionLog.IsEmpty);
        Assert.IsType<MapMutableDirectiveDefinition>(schema.DirectiveDefinitions["map"]);
        Assert.Equal("Http", schema.Features.Get<ConnectorKindMetadata>()?.Kind);
    }

    [Fact]
    public void Parse_Should_Fail_When_ConnectorSchemaRedefinesMap()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "Rest",
            // lang=graphql
            """
            directive @map(from: String) on FIELD_DEFINITION

            type Query {
                a: String @http(route: "/a", selection: "$")
            }
            """);
        var compositionLog = new CompositionLog();

        // act
        var result = new SourceSchemaParser(sourceSchemaText, compositionLog).Parse();

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(compositionLog);
        Assert.Equal("CONNECTOR_DIRECTIVE_REDEFINED", entry.Code);
        Assert.Equal(
            "Schema 'Rest' uses connectors and declares its own '@map' directive with a different signature. "
            + "Rename the directive or remove the declaration.",
            entry.Message);
    }

    [Fact]
    public void Parse_Should_Fail_When_HttpSourceSchemaRedefinesBatchInExtensions()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "Rest",
            // lang=graphql
            """
            schema @httpSource(name: "api", baseUrl: "https://example.com") {
                query: Query
            }

            type Query {
                a: String
            }
            """,
            // lang=graphql
            "directive @batch(size: Int) on FIELD_DEFINITION");
        var compositionLog = new CompositionLog();

        // act
        var result = new SourceSchemaParser(sourceSchemaText, compositionLog).Parse();

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(compositionLog);
        Assert.Equal("CONNECTOR_DIRECTIVE_REDEFINED", entry.Code);
        Assert.Equal(
            "Schema 'Rest' uses connectors and declares its own '@batch' directive with a different signature. "
            + "Rename the directive or remove the declaration.",
            entry.Message);
    }

    [Fact]
    public void Parse_Should_NotLeakTypeExtension_When_AnotherSchemaExtendsHttpMethod()
    {
        // arrange
        var extending = new SourceSchemaText(
            "Extending",
            // lang=graphql
            """
            type Query {
                a: String
            }

            extend enum HttpMethod @deprecated {
                HEAD
                OPTIONS
            }
            """);
        var plain = new SourceSchemaText(
            "Plain",
            // lang=graphql
            """
            type Query {
                a: String
            }
            """);

        // act
        new SourceSchemaParser(extending, new CompositionLog()).Parse();
        var schema = new SourceSchemaParser(plain, new CompositionLog()).Parse().Value;

        // assert
        schema.Types["HttpMethod"].ToString().MatchInlineSnapshot(
            """
            enum HttpMethod {
              GET
              POST
              PUT
              PATCH
              DELETE
            }
            """);
    }

    [Fact]
    public void Parse_Should_NotLeakTypeExtension_When_AnotherSchemaExtendsHttpHeaderInput()
    {
        // arrange
        var extending = new SourceSchemaText(
            "Extending",
            // lang=graphql
            """
            type Query {
                a: String
            }

            extend input HttpHeaderInput {
                extra: String
            }
            """);
        var plain = new SourceSchemaText(
            "Plain",
            // lang=graphql
            """
            type Query {
                a: String
            }
            """);

        // act
        new SourceSchemaParser(extending, new CompositionLog()).Parse();
        var schema = new SourceSchemaParser(plain, new CompositionLog()).Parse().Value;

        // assert
        schema.Types["HttpHeaderInput"].ToString().MatchInlineSnapshot(
            """
            input HttpHeaderInput {
              name: String!
              value: String
              from: String
            }
            """);
    }

    [Fact]
    public void Parse_Should_AddConnectorTypes_When_SchemaDoesNotDeclareThem()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "Products",
            // lang=graphql
            """
            type Query {
                a: String
            }
            """);

        // act
        var schema = new SourceSchemaParser(sourceSchemaText, new CompositionLog()).Parse().Value;

        // assert
        Assert.Equal(
            [
                "ConnectorErrorsInput",
                "FieldSelectionMap",
                "FieldSelectionSet",
                "HttpHeaderInput",
                "HttpMethod",
                "Query",
                "String"
            ],
            schema.Types.Select(t => t.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Merge_Should_OmitConnectorTypes_When_UnreferencedDefinitionsAreKept()
    {
        // arrange
        var sourceSchemaText = new SourceSchemaText(
            "Rest",
            // lang=graphql
            """
            schema @httpSource(name: "api", baseUrl: "https://example.com") {
                query: Query
            }

            type Query {
                a: String @http(route: "/a", selection: "$")
            }
            """);
        var compositionLog = new CompositionLog();
        var schema = ParseAndPreprocess(sourceSchemaText, compositionLog);
        var schemas = ImmutableSortedSet.Create(
            new SchemaByNameComparer<MutableSchemaDefinition>(), schema);
        new SourceSchemaEnricher(schema, schemas).Enrich();
        var merger = new SourceSchemaMerger(
            schemas,
            new SourceSchemaMergerOptions { RemoveUnreferencedDefinitions = false });

        // act
        var result = merger.Merge();

        // assert
        Assert.True(result.IsSuccess);
        Assert.False(result.Value.Types.ContainsName("HttpMethod"));
        Assert.False(result.Value.Types.ContainsName("HttpHeaderInput"));
        Assert.False(result.Value.Types.ContainsName("ConnectorErrorsInput"));
    }

    [Fact]
    public void Compose_Should_Succeed_When_SchemaWithoutConnectorsDeclaresInputNamedLikeBuiltIn()
    {
        // arrange
        SourceSchemaText[] schemas =
        [
            new SourceSchemaText(
                "A",
                // lang=graphql
                """
                type Query {
                    a(i: HttpHeaderInput): String
                }

                input HttpHeaderInput {
                    key: String!
                }
                """),
            new SourceSchemaText(
                "B",
                // lang=graphql
                """
                type Query {
                    b: String
                }
                """)
        ];

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas(
            schemas,
            o => o.Merger.RemoveUnreferencedDefinitions = false);

        // assert
        Assert.True(result.IsSuccess);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void Compose_Should_Succeed_When_SchemaWithoutConnectorsDeclaresObjectNamedLikeBuiltIn()
    {
        // arrange
        SourceSchemaText[] schemas =
        [
            new SourceSchemaText(
                "A",
                // lang=graphql
                """
                type Query {
                    a: HttpMethod
                }

                type HttpMethod {
                    x: String
                }
                """),
            new SourceSchemaText(
                "B",
                // lang=graphql
                """
                type Query {
                    b: String
                }
                """)
        ];

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas(
            schemas,
            o => o.Merger.RemoveUnreferencedDefinitions = false);

        // assert
        Assert.True(result.IsSuccess);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void Definitions_Should_MatchNativeConnectorDirectiveSurface_When_Registered()
    {
        // arrange
        var directives = new[] { "httpSource", "http", "map", "batch" }
            .Select(name => FusionBuiltIns.SourceSchemaDirectives[name].ToString());
        var schema = new SourceSchemaParser(
                new SourceSchemaText(
                    "Rest",
                    // lang=graphql
                    "type Query { a: String }"),
                new CompositionLog())
            .Parse()
            .Value;
        var types = new[] { "HttpMethod", "HttpHeaderInput", "ConnectorErrorsInput" }
            .Select(name => schema.Types[name].ToString());

        // act
        var definitions = directives.Concat(types).ToList();

        // assert
        definitions.MatchInlineSnapshots(
        [
            """
            directive @httpSource(
              name: String!
              baseUrl: String!
              headers: [HttpHeaderInput!]
              pathSegments: String
              queryParams: String
              isSuccess: String
              errors: ConnectorErrorsInput
            ) repeatable on SCHEMA
            """,
            """
            directive @http(
              source: String
              method: HttpMethod = GET
              route: String!
              headers: [HttpHeaderInput!]
              body: String
              queryParams: String
              pathSegments: String
              selection: String!
              isSuccess: String
              errors: ConnectorErrorsInput
            ) repeatable on FIELD_DEFINITION
            """,
            """
            directive @map(selection: String!) on FIELD_DEFINITION
            """,
            """
            directive @batch(maxSize: Int) on FIELD_DEFINITION
            """,
            """
            enum HttpMethod {
              GET
              POST
              PUT
              PATCH
              DELETE
            }
            """,
            """
            input HttpHeaderInput {
              name: String!
              value: String
              from: String
            }
            """,
            """
            input ConnectorErrorsInput {
              message: String
              extensions: String
            }
            """
        ]);
    }

    private static MutableSchemaDefinition ParseAndPreprocess(
        SourceSchemaText sourceSchemaText,
        CompositionLog compositionLog)
    {
        var schema = new SourceSchemaParser(sourceSchemaText, compositionLog).Parse().Value;
        var schemas = ImmutableSortedSet.Create(
            new SchemaByNameComparer<MutableSchemaDefinition>(), schema);

        new SourceSchemaPreprocessor(schema, schemas, compositionLog).Preprocess();

        return schema;
    }
}
