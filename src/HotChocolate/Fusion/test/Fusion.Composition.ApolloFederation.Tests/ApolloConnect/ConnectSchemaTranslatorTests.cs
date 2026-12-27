using System.Collections.Immutable;
using HotChocolate.Fusion.Comparers;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Mapping;
using HotChocolate.Fusion.Options;
using HotChocolate.Fusion.RouterContext;
using HotChocolate.Language;
using HotChocolate.Types.Mutable;
using HotChocolate.Types.Mutable.Serialization;

namespace HotChocolate.Fusion.ApolloConnect;

public sealed class ConnectSchemaTranslatorTests
{
    private const string Links =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.10", import: ["@key"])
        extend schema @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect", "@source"])

        """;

    private const string AliasedConnectLinks =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.10", import: ["@key"])
        extend schema @link(
          url: "https://specs.apollo.dev/connect/v0.4"
          import: [{ name: "@connect", as: "@rest" }, { name: "@source", as: "@origin" }]
        )

        """;

    private const string FederationLink =
        """
        extend schema @link(
          url: "https://specs.apollo.dev/federation/v2.10"
          import: ["@key", "@external", "@requires"]
        )

        """;

    [Fact]
    public void Translate_Should_BindThisToArgument_When_FieldConnectorReadsThis()
    {
        // arrange
        const string schema =
            """
            type Query {
              user: User @connect(http: { GET: "https://example.com/user" }, selection: "id")
            }
            type User @key(fields: "id") {
              id: ID!
              name: String @connect(http: { GET: "https://example.com/users/{$this.id}/name" }, selection: "$" )
            }
            """;

        // act
        var output = ComposeCompact(Links + schema);

        // assert
        output.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query
              @fusion__type(schema: USERS_QUERY_USER_0)
              @fusion__type(schema: USERS_USER_NAME_0) {
              user: User
                @fusion__field(schema: USERS_QUERY_USER_0)
                @fusion__http(
                  schema: USERS_QUERY_USER_0
                  method: "GET"
                  route: "https://example.com/user{$(\"\")->fusion__apollo_template()}"
                  selection: "{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop(\"id\") }"
                )
            }

            type User
              @fusion__type(schema: USERS_QUERY_USER_0)
              @fusion__type(schema: USERS_USER_NAME_0)
              @fusion__lookup(
                schema: USERS_USER_NAME_0
                key: "id"
                field: "fusion__lookup_userById(id: ID!): User"
                map: ["id"]
                path: null
                internal: true
              ) {
              id: ID!
                @fusion__field(schema: USERS_QUERY_USER_0)
                @fusion__field(schema: USERS_USER_NAME_0)
              name: String
                @fusion__field(schema: USERS_USER_NAME_0)
                @fusion__http(
                  schema: USERS_USER_NAME_0
                  method: "GET"
                  route: "https://example.com/users/{$args.fusion__id->fusion__apollo_template()}/name"
                  selection: "$(true)->fusion__apollo_root()"
                  requirements: [{ argument: "fusion__id", map: "id" }]
                )
            }
            """);
    }

    [Fact]
    public void Translate_Should_GenerateLookup_When_ConnectorIsMarkedAsEntity()
    {
        // arrange
        const string schema =
            """
            type Query {
              user(key: ID!): User @connect(
                http: { GET: "https://example.com/users/{$args.key}" }
                selection: "id: key name"
                entity: true
              )
            }
            type User { id: ID! name: String }
            """;

        // act
        var output = ComposeCompact(Links + schema);

        // assert
        output.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query @fusion__type(schema: USERS_QUERY_USER_0) {
              user(key: ID! @fusion__inputField(schema: USERS_QUERY_USER_0)): User
                @fusion__field(schema: USERS_QUERY_USER_0)
                @fusion__http(
                  schema: USERS_QUERY_USER_0
                  method: "GET"
                  route: "https://example.com/users/{$args.key->fusion__apollo_template()}"
                  selection: "{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop(\"key\"), name: $(true)->fusion__apollo_root()->fusion__apollo_prop(\"name\") }"
                )
            }

            type User
              @fusion__type(schema: USERS_QUERY_USER_0)
              @fusion__lookup(
                schema: USERS_QUERY_USER_0
                key: "id"
                field: "user(key: ID!): User"
                map: ["id"]
                path: null
                internal: false
              ) {
              id: ID! @fusion__field(schema: USERS_QUERY_USER_0)
              name: String @fusion__field(schema: USERS_QUERY_USER_0)
            }
            """);
    }

    [Fact]
    public void Translate_Should_GenerateInternalLookup_When_ConnectorIsOnObjectType()
    {
        // arrange
        const string schema =
            """
            type Query {
              user: User @connect(http: { GET: "https://example.com/user" }, selection: "id")
            }
            type User @connect(http: { GET: "https://example.com/users/{$this.id}" }, selection: "id name") {
              id: ID!
              name: String
            }
            """;

        // act
        var output = ComposeCompact(Links + schema);

        // assert
        output.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query
              @fusion__type(schema: USERS_QUERY_FUSION_LOOKUP_USER_0_0)
              @fusion__type(schema: USERS_QUERY_USER_0) {
              user: User
                @fusion__field(schema: USERS_QUERY_USER_0)
                @fusion__http(
                  schema: USERS_QUERY_USER_0
                  method: "GET"
                  route: "https://example.com/user{$(\"\")->fusion__apollo_template()}"
                  selection: "{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop(\"id\") }"
                )
            }

            type User
              @fusion__type(schema: USERS_QUERY_FUSION_LOOKUP_USER_0_0)
              @fusion__type(schema: USERS_QUERY_USER_0)
              @fusion__http(
                schema: USERS_QUERY_FUSION_LOOKUP_USER_0_0
                method: "GET"
                route: "https://example.com/users/{$args.fusion__id->fusion__apollo_template()}"
                selection: "{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop(\"id\"), name: $(true)->fusion__apollo_root()->fusion__apollo_prop(\"name\") }"
              )
              @fusion__lookup(
                schema: USERS_QUERY_FUSION_LOOKUP_USER_0_0
                key: "id"
                field: "fusion__lookup_User_0(fusion__id: ID!): User"
                map: ["id"]
                path: null
                internal: true
              ) {
              id: ID!
                @fusion__field(schema: USERS_QUERY_FUSION_LOOKUP_USER_0_0)
                @fusion__field(schema: USERS_QUERY_USER_0)
              name: String @fusion__field(schema: USERS_QUERY_FUSION_LOOKUP_USER_0_0)
            }
            """);
    }

    [Fact]
    public void Translate_Should_GenerateBatchLookup_When_ObjectTypeConnectorReadsBatch()
    {
        // arrange
        const string schema =
            """
            type Query {
              user: User @connect(http: { GET: "https://example.com/user" }, selection: "id")
            }
            type User @connect(
              http: { POST: "https://example.com/users", body: "$batch.id" }
              selection: "id name"
              batch: { maxSize: 10 }
            ) { id: ID! name: String }
            """;

        // act
        var output = ComposeCompact(Links + schema);

        // assert
        output.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query
              @fusion__type(schema: USERS_QUERY_FUSION_LOOKUP_USER_0_0)
              @fusion__type(schema: USERS_QUERY_USER_0) {
              user: User
                @fusion__field(schema: USERS_QUERY_USER_0)
                @fusion__http(
                  schema: USERS_QUERY_USER_0
                  method: "GET"
                  route: "https://example.com/user{$(\"\")->fusion__apollo_template()}"
                  selection: "{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop(\"id\") }"
                )
            }

            type User
              @fusion__type(schema: USERS_QUERY_FUSION_LOOKUP_USER_0_0)
              @fusion__type(schema: USERS_QUERY_USER_0)
              @fusion__http(
                schema: USERS_QUERY_FUSION_LOOKUP_USER_0_0
                method: "POST"
                route: "https://example.com/users{$(\"\")->fusion__apollo_template()}"
                body: "$args.batch->fusion__apollo_prop(\"id\")"
                selection: "[{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop(\"id\"), name: $(true)->fusion__apollo_root()->fusion__apollo_prop(\"name\") }]"
                batchArgument: "batch"
                batchMaxSize: 10
                batchKey: "{ id }"
              )
              @fusion__lookup(
                schema: USERS_QUERY_FUSION_LOOKUP_USER_0_0
                key: "id"
                field: "fusion__lookup_fusion__lookup_User_0(batch: fusion__lookup_User_0_key!): User"
                map: ["{ id }"]
                path: null
                internal: true
              ) {
              id: ID!
                @fusion__field(schema: USERS_QUERY_FUSION_LOOKUP_USER_0_0)
                @fusion__field(schema: USERS_QUERY_USER_0)
              name: String @fusion__field(schema: USERS_QUERY_FUSION_LOOKUP_USER_0_0)
            }

            input fusion__lookup_User_0_key
              @fusion__type(schema: USERS_QUERY_FUSION_LOOKUP_USER_0_0) {
              id: ID! @fusion__inputField(schema: USERS_QUERY_FUSION_LOOKUP_USER_0_0)
            }
            """);
    }

    [Fact]
    public void Translate_Should_EmitMap_When_ConnectorHasNoHttp()
    {
        // arrange
        const string schema =
            """
            type Query {
              user: User @connect(http: { GET: "https://example.com/user" }, selection: "id")
            }
            type User @key(fields: "id") {
              id: ID!
              label: String @connect(selection: "$this.id")
            }
            """;

        // act
        var output = ComposeCompact(Links + schema);

        // assert
        output.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query
              @fusion__type(schema: USERS_QUERY_USER_0)
              @fusion__type(schema: USERS_USER_LABEL_0) {
              user: User
                @fusion__field(schema: USERS_QUERY_USER_0)
                @fusion__http(
                  schema: USERS_QUERY_USER_0
                  method: "GET"
                  route: "https://example.com/user{$(\"\")->fusion__apollo_template()}"
                  selection: "{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop(\"id\") }"
                )
            }

            type User
              @fusion__type(schema: USERS_QUERY_USER_0)
              @fusion__type(schema: USERS_USER_LABEL_0)
              @fusion__lookup(
                schema: USERS_USER_LABEL_0
                key: "id"
                field: "fusion__lookup_userById(id: ID!): User"
                map: ["id"]
                path: null
                internal: true
              ) {
              id: ID!
                @fusion__field(schema: USERS_QUERY_USER_0)
                @fusion__field(schema: USERS_USER_LABEL_0)
              label: String
                @fusion__field(schema: USERS_USER_LABEL_0)
                @fusion__map(
                  schema: USERS_USER_LABEL_0
                  selection: "$args.fusion__id"
                  requirements: [{ argument: "fusion__id", map: "id" }]
                )
            }
            """);
    }

    [Theory]
    [InlineData("User", "$.user { id: $.'user-id' }", "id")]
    [InlineData("[User!]!", "$.users { id: $.'user-id' }", "id")]
    [InlineData("User", "id ...$.details", "id")]
    [InlineData("[User!]!", "id ...$.details", "id")]
    [InlineData("User", "id $.info { unrelated }", "id unrelated")]
    [InlineData("[User!]!", "id $.info { unrelated }", "id unrelated")]
    public void Translate_Should_PreserveProvidedFields_When_SelectionProjectsACall(
        string returnType,
        string selection,
        string fields)
    {
        // arrange
        var schema = $$"""
            type Query {
              user: {{returnType}} @connect(http: { GET: "https://example.com/user" }, selection: "{{selection}}")
            }
            type User { id: ID! {{(fields == "id" ? "" : "unrelated: String")}} }
            """;

        // act
        var output = Compose(Links + schema);

        // assert
        Assert.Equal(["@fusion__http("], ReadLines(output, "@fusion__http("));
        Assert.Equal(fields.Split(' '), GetFields(output, "User"));
    }

    [Theory]
    [InlineData("id: \"findUser\",", "label: \"findUser\"")]
    [InlineData("", null)]
    public void Translate_Should_EmitCoordinateAndOnlyTheIdAsLabel_When_ConnectorHasAnOptionalId(
        string id,
        string? label)
    {
        // arrange
        var schema = $$"""
            type Query {
              user: ID @connect({{id}} http: { GET: "https://example.com/user" }, selection: "id")
            }
            """;

        // act
        var output = Compose(Links + schema);

        // assert
        string[] expectedLabels = label is null ? [] : [label];
        Assert.Equal(["coordinate: \"Query.user#0\""], ReadLines(output, "coordinate: \""));
        Assert.Equal(expectedLabels, ReadLines(output, "label: \""));
    }

    [Theory]
    [InlineData("id: \"first\",", "id: \"second\",", "label: \"first\"", "label: \"second\"")]
    [InlineData("", "", null, null)]
    public void Translate_Should_EmitOneCoordinatePerConnector_When_FieldHasTwoConnectors(
        string firstId,
        string secondId,
        string? firstLabel,
        string? secondLabel)
    {
        // arrange
        var schema = $$"""
            type Query {
              user: ID
                @connect({{firstId}} http: { GET: "https://example.com/first" }, selection: "id")
                @connect({{secondId}} http: { GET: "https://example.com/second" }, selection: "id")
            }
            """;

        // act
        var output = Compose(Links + schema);

        // assert
        string[] expectedLabels = firstLabel is null ? [] : [firstLabel, secondLabel!];
        Assert.Equal(
            ["coordinate: \"Query.user#0\"", "coordinate: \"Query.user#1\""],
            ReadLines(output, "coordinate: \""));
        Assert.Equal(expectedLabels, ReadLines(output, "label: \""));
    }

    [Theory]
    [InlineData("id: \"first\",", "", "first", null)]
    [InlineData("", "id: \"second\",", null, "second")]
    public void Translate_Should_NameTypeConnectorsByTypeAndPosition_When_TypeHasTwoConnectors(
        string firstId,
        string secondId,
        string? firstLabel,
        string? secondLabel)
    {
        // arrange
        var schema = $$"""
            type Query {
              user: User @connect(http: { GET: "https://example.com/user" }, selection: "id")
            }
            type User @key(fields: "id")
              @connect({{firstId}} http: { GET: "https://example.com/first/{$this.id}" }, selection: "id name")
              @connect({{secondId}} http: { GET: "https://example.com/second/{$this.id}" }, selection: "id name")
            {
              id: ID!
              name: String
            }
            """;

        // act
        var output = Compose(Links + schema);

        // assert
        string[] expected =
        [
            "Query.user#0",
            firstLabel is null ? "User#0" : $"User#0 {firstLabel}",
            secondLabel is null ? "User#1" : $"User#1 {secondLabel}"
        ];
        Assert.Equal(expected, ReadCoordinatesWithLabels(output));
    }

    [Fact]
    public void Translate_Should_NameTypeConnectorByTypeAndPosition_When_ConnectorReadsBatch()
    {
        // arrange
        const string schema =
            """
            type Query {
              user: User @connect(http: { GET: "https://example.com/user" }, selection: "id")
            }
            type User @connect(
              http: { POST: "https://example.com/users", body: "$batch.id" }
              selection: "id name"
              batch: { maxSize: 10 }
            ) { id: ID! name: String }
            """;

        // act
        var output = Compose(Links + schema);

        // assert
        Assert.Equal(
            ["Query.user#0", "User#0"],
            ReadCoordinatesWithLabels(output));
    }

    [Fact]
    public void Translate_Should_NameTheTypeInTheError_When_GeneratedSchemaOfTypeConnectorIsTaken()
    {
        // arrange
        const string schema =
            """
            type Query {
              user: User @connect(http: { GET: "https://example.com/user" }, selection: "id")
            }
            type User @key(fields: "id")
              @connect(http: { GET: "https://example.com/users/{$this.id}" }, selection: "id name")
            { id: ID! name: String }
            """;
        var log = new CompositionLog();

        // act
        var result = new SchemaComposer(
            [
                new SourceSchemaText("users", Links + schema),
                new SourceSchemaText(
                    "users_Query_fusion__lookup_User_0_0",
                    "type Query { a: String }")
            ],
            new SchemaComposerOptions(),
            log).Compose();

        // assert
        Assert.True(result.IsFailure);
        var error = Assert.Single(log, entry => entry.Code == "CONFLICTING_SOURCE_SCHEMA_NAME");
        Assert.Equal(
            "The source schema 'users_Query_fusion__lookup_User_0_0' generated for the connector on "
            + "'User' in schema 'users' conflicts with the source schema name "
            + "'users_Query_fusion__lookup_User_0_0'.",
            error.Message);
    }

    [Theory]
    [InlineData("find-user", "Apollo connector id 'find-user' is not a GraphQL name.")]
    [InlineData("findUser", "Apollo connector id 'findUser' is already used in schema 'users'.")]
    public void Translate_Should_RejectId_When_InvalidOrDuplicate(string id, string message)
    {
        // arrange
        var schema = $$"""
            type Query {
              user: ID @connect(id: "findUser", http: { GET: "https://example.com/user" }, selection: "id")
              other: ID @connect(id: "{{id}}", http: { GET: "https://example.com/other" }, selection: "id")
            }
            """;

        // act
        var errors = ComposeErrors(Links + schema);

        // assert
        var error = Assert.Single(errors);
        Assert.Equal("CONNECT_INVALID_ID", error.Code);
        Assert.Equal(message, error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData(Links)]
    public void Translate_Should_RejectInternalFunctions_When_NativeDirectiveWasAuthored(string links)
    {
        // arrange
        const string authored = """
            authored: String @http(
              route: "https://example.com/value{$(\"\")->fusion__apollo_template()}"
              selection: "value"
            )
            """;
        var translated = links.Length > 0
            ? """translated: String @connect(http: { GET: "https://example.com/value" }, selection: "$")"""
            : "";
        var schema = $$"""
            type Query { {{translated}} {{authored}} }
            """;

        // act
        var errors = ComposeErrors(links + schema);

        // assert
        var error = Assert.Single(errors);
        Assert.Equal("Query.authored", error.Coordinate.ToString());
        Assert.Equal(
            """
            The function 'fusion__apollo_template' is reserved and cannot be called in '@http route' on 'Query.authored' in schema 'users'.
            """,
            error.Message);
    }

    [Fact]
    public void Translate_Should_PassInternalFunctions_When_DirectiveWasGenerated()
    {
        // arrange
        const string schema = """
            type Query {
              value: String @connect(http: { GET: "https://example.com/value" }, selection: "$")
            }
            """;

        // act
        var output = Compose(Links + schema);

        // assert
        Assert.Equal(
            """
            route: "https://example.com/value{$(\"\")->fusion__apollo_template()}"
            """,
            Assert.Single(ReadLines(output, "route: \"")));
    }

    [Theory]
    [InlineData("selection", "fusion__optional", 2)]
    [InlineData("selection", "fusion__apollo_template", 2)]
    [InlineData("selection", "bogus", 2)]
    [InlineData("selection", "encode", 2)]
    [InlineData("selection", "decode", 2)]
    [InlineData("route", "fusion__optional", 29)]
    [InlineData("route", "bogus", 29)]
    [InlineData("header", "fusion__optional", 9)]
    [InlineData("header", "bogus", 9)]
    [InlineData("baseURL", "fusion__optional", 31)]
    [InlineData("baseURL", "bogus", 31)]
    public void Translate_Should_RejectMethod_When_ApolloDoesNotDefineIt(
        string place,
        string method,
        int column)
    {
        // arrange
        var schema = place switch
        {
            "selection" => $$"""
                type Query {
                  value: String @connect(
                    http: { GET: "https://example.com/value" }
                    selection: "$->{{method}}"
                  )
                }
                """,
            "route" => $$"""
                type Query {
                  value: String @connect(
                    http: { GET: "https://example.com/value/{$->{{method}}}" }
                    selection: "$"
                  )
                }
                """,
            "header" => $$"""
                type Query {
                  value(a: String): String @connect(
                    http: {
                      GET: "https://example.com/value"
                      headers: [{ name: "x", value: "{$args.a->{{method}}}" }]
                    }
                    selection: "$"
                  )
                }
                """,
            _ => $$"""
                extend schema @source(
                  name: "api"
                  http: { baseURL: "https://example.com/{$config.a->{{method}}}" }
                )
                type Query {
                  value: String @connect(source: "api", http: { GET: "/value" }, selection: "$")
                }
                """
        };

        // act
        var errors = ComposeErrors(Links + schema);

        // assert
        var error = Assert.Single(errors);
        Assert.Equal("CONNECT_INVALID_MAPPING", error.Code);
        Assert.Equal(
            $"The method '->{method}' is not defined in the Apollo mapping language."
            + $" (line 1, column {column})",
            error.Message);
    }

    [Fact]
    public void Translate_Should_RejectEncode_When_ApolloDoesNotExposeItAsPublicMethod()
    {
        // arrange
        const string schema = """
            type Query {
              value: String @connect(
                http: { GET: "https://example.com/value" }
                selection: "$->encode()"
              )
            }
            """;

        // act
        var errors = ComposeErrors(Links + schema);

        // assert
        var error = Assert.Single(errors);
        Assert.Equal("CONNECT_INVALID_MAPPING", error.Code);
        Assert.Equal(
            "The method '->encode' is not defined in the Apollo mapping language."
            + " (line 1, column 2)",
            error.Message);
    }

    [Theory]
    [InlineData("{$args.x}", 21)]
    [InlineData("{$this.x}", 21)]
    [InlineData("{$request.headers.x}", 21)]
    [InlineData("{$args.id}", 21)]
    [InlineData("{$config.id->add($request.id)}", 21)]
    [InlineData("{$(2)->as($local, $args.id)->add($local)}", 21)]
    [InlineData("{$(2)->as($local, $local)->add($local)}", 21)]
    [InlineData("{$(2)->as($local)->add($local)}{$local}", 52)]
    [InlineData("{$($(2)->as($local)) ?? $local}", 21)]
    public void Translate_Should_RejectBaseUrl_When_ItReadsVariablesOtherThanConfigAndEnv(
        string template,
        int column)
    {
        // arrange
        var schema = $$"""
            extend schema @source(name: "api", http: { baseURL: "https://example.com/{{template}}" })
            type Query {
              value: String @connect(source: "api", http: { GET: "/value" }, selection: "$")
            }
            """;

        // act
        var errors = ComposeErrors(Links + schema);

        // assert
        var error = Assert.Single(errors);
        Assert.Equal("CONNECT_INVALID_MAPPING", error.Code);
        Assert.Equal(
            $"The baseURL of source 'api' can only use $config and $env. (line 1, column {column})",
            error.Message);
    }

    [Theory]
    [InlineData("{$(2)->as($local)->add($local)}")]
    [InlineData("{$(2)->as($local, $config.value)->add($local)}")]
    public void Translate_Should_AcceptBaseUrl_When_LocalVariableIsBoundInPath(string template)
    {
        // arrange
        var schema = $$"""
            extend schema @source(name: "api", http: { baseURL: "https://example.com/{{template}}" })
            type Query {
              value: String @connect(source: "api", http: { GET: "/value" }, selection: "$")
            }
            """;

        // act
        var sources = PreprocessHttpSources(Links + schema);

        // assert
        Assert.Single(sources);
    }

    [Theory]
    [InlineData(
        "/user",
        "id 'user-id': $.id",
        "The Apollo mapping quoted output key is not supported yet. (line 1, column 4)")]
    [InlineData(
        "/user",
        "id ...$.a { '': $.b }",
        "The Apollo mapping quoted output key is not supported yet. (line 1, column 13)")]
    [InlineData(
        "/user",
        "id: $.id->as(1)",
        "The Apollo mapping as binding is not supported yet. (line 1, column 9)")]
    [InlineData(
        "/{$.id->as(1)}",
        "id",
        "The Apollo mapping as binding is not supported yet. (line 1, column 26)")]
    public void Translate_Should_ReportInvalidMapping_When_ConverterDoesNotSupportConstruct(
        string path,
        string selection,
        string message)
    {
        // arrange
        var schema = $$"""
            type Query {
              user: User @connect(http: { GET: "https://example.com{{path}}" }, selection: "{{selection}}")
            }
            type User { id: ID }
            """;

        // act
        var errors = ComposeErrors(Links + schema);

        // assert
        var error = Assert.Single(errors);
        Assert.Equal("CONNECT_INVALID_MAPPING", error.Code);
        Assert.Equal("Query.user", error.Coordinate.ToString());
        Assert.EndsWith(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_Should_RejectInternalFunction_When_OnlyAnotherDirectiveWasTranslated()
    {
        // arrange
        const string route = """route: "https://example.com/{$(\"\")->fusion__apollo_template()}" """;
        var log = new CompositionLog();
        var schema = new SourceSchemaParser(
            new SourceSchemaText(
                "users",
                $$"""
                type Query {
                  generated: String @http({{route}} selection: "value")
                  authored: String @http({{route}} selection: "value")
                }
                """),
            log).Parse().Value;
        var translated = new TranslatedConnectDirectives();
        translated.Add(schema.QueryType!.Fields["generated"].Directives["http"].Single(), null);
        schema.Features.Set(translated);
        var routerContext = new RouterContextComposer([schema], null, log).Compose().Value;

        // act
        SourceMappingValidation.Validate(schema, routerContext, connector: true, log);

        // assert
        Assert.Equal(
            "'fusion__apollo_template()' is not allowed in 'route' ('users', 'Query.authored', 1:29): "
            + "internal functions cannot be used in authored mappings.",
            Assert.Single(log).Message);
    }

    [Theory]
    [InlineData("users", "fusion__context", "fusion__context")]
    [InlineData("users", "fusion__context.a.b", "fusion__context")]
    [InlineData("users", "fusion__config_users_api", "fusion__config_users_api")]
    [InlineData("native", "fusion__context.a", "fusion__context")]
    [InlineData("native", "fusion__config_users_api", "fusion__config_users_api")]
    [InlineData("native", "fusion__config_users_api.a.b", "fusion__config_users_api")]
    [InlineData("users", "fusion__env_T", "fusion__env_T")]
    [InlineData("native", "fusion__env_T", "fusion__env_T")]
    public void Compose_Should_RejectAuthoredContextRead_When_ItReadsGeneratedContextField(
        string authoredSchemaName,
        string path,
        string field)
    {
        // arrange
        var authored = $$"""
            other: String @http(
              route: "https://example.com/{$context.{{path}}}"
              selection: "value"
            )
            """;
        var apollo = $$"""
            extend schema @source(
              name: "api"
              http: {
                baseURL: "https://example.com"
                headers: [{ name: "a", value: "{$config.x}" }]
              }
            )
            type Query {
              user: User @connect(
                source: "api"
                http: {
                  GET: "/u"
                  headers: [
                    { name: "b", value: "{$context.x}" }
                    { name: "c", value: "{$env.T}" }
                  ]
                }
                selection: "id"
              )
              {{(authoredSchemaName == "users" ? authored : "")}}
            }
            type User { id: ID }
            """;
        SourceSchemaText[] schemas = authoredSchemaName == "users"
            ? [new SourceSchemaText("users", Links + apollo)]
            : [
                new SourceSchemaText("users", Links + apollo),
                new SourceSchemaText("native", $"type Query {{ {authored} }}")
            ];
        var log = new CompositionLog();

        // act
        var result = new SchemaComposer(schemas, new SchemaComposerOptions(), log).Compose();

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(
            $"'{field}' is not allowed in 'route' ('{authoredSchemaName}', 'Query.other', 1:31): "
            + "only mappings generated by the Apollo connect translation can read this field.",
            Assert.Single(log, entry => entry.Severity == LogSeverity.Error).Message);
    }

    [Theory]
    [InlineData(
        "fusion__tenant",
        "input ShopContext @routerContext { "
        + "fusion__tenant: String @fromEnvironmentVariable(name: \"T\") }")]
    [InlineData(
        "auth.fusion__x",
        "input ShopContext @routerContext { auth: Auth } "
        + "input Auth { fusion__x: String @fromEnvironmentVariable(name: \"T\") }")]
    public void Compose_Should_KeepAuthoredContextRead_When_NativeSchemaDeclaresFusionNamedField(
        string path,
        string declaration)
    {
        // arrange
        var native = $$"""
            type Query {
              other: String @http(
                route: "https://example.com/{$context.{{path}}}"
                selection: "value"
              )
            }
            {{declaration}}
            """;
        var log = new CompositionLog();

        // act
        var result = new SchemaComposer(
            [new SourceSchemaText("native", native)],
            new SchemaComposerOptions { Merger = { AddFusionDefinitions = false } },
            log).Compose();

        // assert
        Assert.True(result.IsSuccess, string.Join('\n', log.Select(e => e.Message)));
        Assert.Equal(
            $$"""
            schema {
              query: Query
            }

            type Query @fusion__type(schema: NATIVE_QUERY_OTHER_0) {
              other: String
                @fusion__field(schema: NATIVE_QUERY_OTHER_0)
                @fusion__http(
                  schema: NATIVE_QUERY_OTHER_0
                  method: "GET"
                  route: "https://example.com/{$context.{{path}}}"
                  selection: "value"
                )
            }
            """,
            result.Value.ToString());
    }

    [Theory]
    [InlineData(
        "fusion__tenant",
        "input ShopContext @routerContext { "
        + "fusion__tenant: String @fromEnvironmentVariable(name: \"T\") }")]
    [InlineData(
        "auth.fusion__x",
        "input ShopContext @routerContext { auth: Auth } "
        + "input Auth { fusion__x: String @fromEnvironmentVariable(name: \"T\") }")]
    public void Compose_Should_KeepAuthoredContextRead_When_FusionNamedFieldSitsNextToApolloSchema(
        string path,
        string declaration)
    {
        // arrange
        const string apollo = """
            type Query {
              user: User @connect(
                http: {
                  GET: "https://example.com/u"
                  headers: [{ name: "a", value: "{$context.x}" }, { name: "e", value: "{$env.T}" }]
                }
                selection: "id"
              )
            }
            type User { id: ID }
            """;
        var native = $$"""
            type Query {
              other: String @http(
                route: "https://example.com/{$context.{{path}}}"
                selection: "value"
              )
            }
            {{declaration}}
            """;
        var log = new CompositionLog();

        // act
        var result = new SchemaComposer(
            [new SourceSchemaText("users", Links + apollo), new SourceSchemaText("native", native)],
            new SchemaComposerOptions { Merger = { AddFusionDefinitions = false } },
            log).Compose();

        // assert
        Assert.True(result.IsSuccess, string.Join('\n', log.Select(e => e.Message)));
        Assert.Equal(
            $$"""
            schema {
              query: Query
            }

            type Query
              @fusion__type(schema: NATIVE_QUERY_OTHER_0)
              @fusion__type(schema: USERS_QUERY_USER_0) {
              other: String
                @fusion__field(schema: NATIVE_QUERY_OTHER_0)
                @fusion__http(
                  schema: NATIVE_QUERY_OTHER_0
                  method: "GET"
                  route: "https://example.com/{$context.{{path}}}"
                  selection: "value"
                )
              user: User
                @fusion__field(schema: USERS_QUERY_USER_0)
                @fusion__http(
                  schema: USERS_QUERY_USER_0
                  method: "GET"
                  route: "https://example.com/u{$(\"\")->fusion__apollo_template()}"
                  headers: [
                    {
                      name: "a"
                      value: "{$context.fusion__context->fusion__apollo_prop(\"x\")->fusion__apollo_template()}"
                    }
                    {
                      name: "e"
                      value: "{$context.fusion__env_T->fusion__apollo_template()}"
                    }
                  ]
                  selection: "{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop(\"id\") }"
                )
            }

            type User @fusion__type(schema: USERS_QUERY_USER_0) {
              id: ID @fusion__field(schema: USERS_QUERY_USER_0)
            }
            """,
            result.Value.ToString());
    }

    [Fact]
    public void Translate_Should_EmitHttpSource_When_OneSchemaExtensionLinksAndDeclaresSource()
    {
        // arrange
        const string schema = """
            extend schema
              @link(url: "https://specs.apollo.dev/federation/v2.10", import: ["@key"])
              @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect", "@source"])
              @source(name: "api", http: { baseURL: "https://example.com" })
            type Query {
              value: String @connect(source: "api", http: { GET: "/value" }, selection: "$")
            }
            """;

        // act
        var sources = PreprocessHttpSources(schema);

        // assert
        Assert.Equal(["@httpSource(name: \"api\", baseUrl: \"https://example.com\")"], sources);
    }

    [Fact]
    public void Translate_Should_EmitHttpSource_When_SchemaHasNoRootType()
    {
        // arrange
        const string schema = """
            extend schema @source(name: "api", http: { baseURL: "https://example.com" })
            type User
              @key(fields: "id")
              @connect(source: "api", http: { GET: "/users/{$this.id}" }, selection: "id name") {
              id: ID!
              name: String
            }
            """;

        // act
        var sources = PreprocessHttpSources(Links + schema);

        // assert
        Assert.Equal(["@httpSource(name: \"api\", baseUrl: \"https://example.com\")"], sources);
    }

    [Fact]
    public void Translate_Should_NameEachHttpSourceAfterItsApolloSource_When_SourcesAreTranslated()
    {
        // arrange
        const string schema = """
            extend schema @source(name: "products", http: { baseURL: "https://example.com" })
            extend schema @source(name: "reviews", http: { baseURL: "https://example.org" })
            type Query {
              product: String @connect(source: "products", http: { GET: "/p" }, selection: "$")
              review: String @connect(source: "reviews", http: { GET: "/r" }, selection: "$")
            }
            """;

        // act
        var sources = PreprocessHttpSources(Links + schema);

        // assert
        Assert.Equal(
            [
                "@httpSource(name: \"products\", baseUrl: \"https://example.com\")",
                "@httpSource(name: \"reviews\", baseUrl: \"https://example.org\")"
            ],
            sources);
    }

    [Theory]
    [InlineData("v0.4")]
    [InlineData("v0.9")]
    public void Compose_Should_MatchFederationOutput_When_ConnectLinkIsNotApplied(string version)
    {
        // arrange
        const string schema = """
            type Query { user: User }
            type User @key(fields: "id") { id: ID! name: String }
            """;
        var connectLink = $$"""
            extend schema @link(
              url: "https://specs.apollo.dev/connect/{{version}}"
              import: ["@connect"]
            )

            """;

        // act
        var linked = Compose(FederationLink + connectLink + schema);

        // assert
        Assert.Equal(Compose(FederationLink + schema), linked);
    }

    [Fact]
    public void Compose_Should_MatchFederationOutput_When_UnappliedConnectLinkSitsNextToRequires()
    {
        // arrange
        const string connectLink = """
            extend schema @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect"])

            """;
        const string schema = """
            type Query { product: Product }
            type Product @key(fields: "id") {
              id: ID!
              weight: Int @external
              shipping: Int @requires(fields: "weight")
            }
            """;
        var other = new SourceSchemaText(
            "other",
            FederationLink + """
                type Query { other: String }
                type Product @key(fields: "id") { id: ID! weight: Int }
                """);

        // act
        var linked = Compose(FederationLink + connectLink + schema, other);

        // assert
        Assert.Equal(Compose(FederationLink + schema, other), linked);
    }

    [Fact]
    public void Compose_Should_KeepUndeclaredLinkError_When_ConnectLinkIsNotAppliedWithoutFederation()
    {
        // arrange
        const string schema = """
            extend schema @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect"])
            type Query { user: String }
            """;

        // act
        var errors = ComposeErrors(schema);

        // assert
        Assert.Equal(
            "The directive '@link' on 'schema' is not defined in the schema. (Schema: 'users')",
            Assert.Single(errors).Message);
    }

    [Fact]
    public void Translate_Should_EmitRouterContextBindings_When_ExternalVariablesAreReferenced()
    {
        // arrange
        const string schema = """
            extend schema @source(name: "crm", http: { baseURL: "https://example.com", path: "$config.prefix" })
            type Query {
              value: String @connect(
                source: "crm"
                http: { GET: "/{$config.paths.user}/{$env.TENANT}/{$context.claims.user}" }
                selection: "value"
              )
            }
            """;

        // act
        var output = Compose(Links + schema);

        // assert
        var lines = new[]
        {
            "fusion__config_users_crm:",
            "fusion__env_TENANT:",
            "fusion__context:",
            "pathSegments: \"",
            "route: \""
        }.SelectMany(prefix => ReadLines(output, prefix));
        string.Join('\n', lines).MatchInlineSnapshot(
            """
            fusion__config_users_crm: fusion__Any @fusion__inaccessible @fusion__from_settings(path: "$.sourceSchemas.crm.config")
            fusion__env_TENANT: String @fusion__from_environment_variable(name: "TENANT")
            fusion__context: fusion__Any @fusion__inaccessible @fusion__from_router_context(path: "$")
            pathSegments: "$context.fusion__config_users_crm->fusion__apollo_prop(\"prefix\")"
            route: "/{$context.fusion__config_users_crm->fusion__apollo_prop(\"paths\")->fusion__apollo_prop(\"user\")->fusion__apollo_template()}/{$context.fusion__env_TENANT->fusion__apollo_template()}/{$context.fusion__context->fusion__apollo_prop(\"claims\")->fusion__apollo_prop(\"user\")->fusion__apollo_template()}"
            """);
    }

    [Fact]
    public void Translate_Should_CollapseRouterContextFields_When_SchemasShareAnEnvironmentVariable()
    {
        // arrange
        const string first = """
            type Query { first: String @connect(http: { GET: "https://example.com/{$env.TENANT}" }, selection: "value") }
            """;
        const string second = """
            type Query { second: String @connect(http: { GET: "https://example.com/{$env.TENANT}" }, selection: "value") }
            """;

        // act
        var output = Compose(Links + first, new SourceSchemaText("other", Links + second));

        // assert
        var definition = Utf8GraphQLParser.Parse(output).Definitions
            .OfType<InputObjectTypeDefinitionNode>()
            .Single(type => type.Name.Value == "fusion__RouterContext");
        Assert.Equal(
            ["fusion__env_TENANT", "http"],
            definition.Fields.Select(field => field.Name.Value));
    }

    [Fact]
    public void Translate_Should_ReportBothSchemas_When_GeneratedRouterContextFieldsCollide()
    {
        // arrange
        const string first = """
            extend schema @source(name: "crm_eu", http: { baseURL: "https://example.com" })
            type Query {
              first: String @connect(source: "crm_eu", http: { GET: "/{$config.user}" }, selection: "value")
            }
            """;
        const string second = """
            extend schema @source(name: "eu", http: { baseURL: "https://example.com" })
            type Query {
              second: String @connect(source: "eu", http: { GET: "/{$config.user}" }, selection: "value")
            }
            """;
        var log = new CompositionLog();
        var composer = new SchemaComposer(
            [
                new SourceSchemaText("users", Links + first),
                new SourceSchemaText("users_crm", Links + second)
            ],
            new SchemaComposerOptions(),
            log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        var error = Assert.Single(log, entry => entry.Severity == LogSeverity.Error);
        Assert.Equal("CONNECT_ROUTER_CONTEXT_COLLISION", error.Code);
        Assert.Equal(
            """
            The generated router context field 'fusion__config_users_crm_eu' in schema 'users_crm' conflicts with another field from 'users'.
            """,
            error.Message);
    }

    [Theory]
    [InlineData(
        "api",
        Links + """
        extend schema @source(name: "api", http: { baseURL: "https://example.com" })
        type Query { order: Order @connect(source: "api", http: { GET: "/x" }, selection: "id") }
        type Order { id: ID! }
        """,
        """
        The source 'api' in schema 'users' is also declared in schema 'orders'. Source names share one namespace in the source schema settings, so they must be unique.
        """)]
    [InlineData(
        "orders",
        """
        type Query { order: Order }
        type Order { id: ID! }
        """,
        """
        The source 'orders' in schema 'users' has the name of the source schema 'orders'. Source names and source schema names share one namespace in the source schema settings, so they must be unique.
        """)]
    public void Compose_Should_ReportSourceNameConflict_When_ApolloSourceNameIsNotUnique(
        string sourceName,
        string orders,
        string expectedMessage)
    {
        // arrange
        var users = $$"""
            {{Links}}
            extend schema @source(name: "{{sourceName}}", http: { baseURL: "https://example.com" })
            type Query {
              product: Product @connect(source: "{{sourceName}}", http: { GET: "/x" }, selection: "id")
            }
            type Product { id: ID! }
            """;
        var log = new CompositionLog();

        // act
        var result = new SchemaComposer(
            [new SourceSchemaText("users", users), new SourceSchemaText("orders", orders)],
            new SchemaComposerOptions(),
            log).Compose();

        // assert
        Assert.True(result.IsFailure);
        var error = Assert.Single(log);
        Assert.Equal(
            ("CONNECTOR_SOURCE_NAME_CONFLICT", LogSeverity.Error, "users", null),
            (error.Code, error.Severity, error.Schema?.Name, error.Coordinate));
        Assert.Equal(expectedMessage, error.Message);
    }

    [Fact]
    public void AddTranslatedFields_Should_ReturnOriginalDefinition_When_SchemaIsNative()
    {
        // arrange
        var log = new CompositionLog();
        var schema = SchemaParser.Parse("type Query { value: String }");
        var composer = new RouterContextComposer([schema], null, log);
        var original = composer.Compose().Value;

        // act
        var extended = composer.AddTranslatedFields(original).Value;

        // assert
        Assert.Same(original, extended);
    }

    [Theory]
    [InlineData(
        "", "connect", "HCV0026",
        """
        The directive '@connect' on 'Query.value' is not defined in the schema. (Schema: 'users')
        """)]
    [InlineData(
        Links, "conect", "HCV0026",
        """
        The directive '@conect' on 'Query.value' is not defined in the schema. (Schema: 'users')
        """)]
    [InlineData(
        """extend schema @link(url: "https://specs.apollo.dev/connect/v0.5", import: ["@connect"])""",
        "connect",
        "CONNECT_VERSION_NOT_SUPPORTED",
        """
        The connect specification version 'v0.5' in schema 'users' is not supported. Supported versions are v0.1 to v0.4.
        """)]
    public void Translate_Should_NotBindDirective_When_ConnectNameOrVersionIsNotRecognized(
        string links,
        string directive,
        string expectedCode,
        string expected)
    {
        // arrange
        var schema = $$"""
            {{links}}
            type Query { value: String @{{directive}}(selection: "value") }
            """;

        // act
        var errors = ComposeErrors(schema);

        // assert
        var error = Assert.Single(errors);
        Assert.Equal(expectedCode, error.Code);
        Assert.Equal(expected, error.Message);
    }

    [Fact]
    public void Compose_Should_LogOneEntry_When_UnsupportedConnectVersionIsApplied()
    {
        // arrange
        const string schema =
            """
            extend schema @link(url: "https://specs.apollo.dev/connect/v0.5", import: ["@connect"])
            type Query { value: String @connect(selection: "value") }
            """;
        var log = new CompositionLog();

        // act
        var result = new SchemaComposer(
            [new SourceSchemaText("users", schema)], new SchemaComposerOptions(), log).Compose();

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal("CONNECT_VERSION_NOT_SUPPORTED", entry.Code);
    }

    [Theory]
    [InlineData(
        "type connect__JSONSelection { a: String }",
        "connect__JSONSelection",
        "Scalar",
        "Object")]
    [InlineData(
        "type connect__HTTPHeaderMapping { a: String }",
        "connect__HTTPHeaderMapping",
        "InputObject",
        "Object")]
    public void Compose_Should_ReturnErrorWithoutThrowing_When_ConnectTypeIsDeclaredAsAnotherKind(
        string declaration,
        string typeName,
        string expectedKind,
        string actualKind)
    {
        // arrange
        var schema = $$"""
            {{Links}}
            {{declaration}}
            type Query { value: String @connect(http: { GET: "https://example.com/value" }, selection: "$") }
            """;

        // act
        var errors = ComposeErrors(schema);

        // assert
        var error = Assert.Single(errors);
        Assert.Equal("CONNECT_INVALID_CONNECTOR", error.Code);
        Assert.Equal(
            $"The type '{typeName}' that the connect specification uses in schema 'users' must "
            + $"be of kind '{expectedKind}', but the schema declares it as kind '{actualKind}'.",
            error.Message);
    }

    [Theory]
    [InlineData(Links, "connect", "directive @connect(selection: String!) on FIELD_DEFINITION")]
    [InlineData("""
        extend schema @link(url: "https://specs.apollo.dev/connect/v0.4", import: [{ name: "@connect", as: "@rest" }])
        """, "rest", "")]
    public void Translate_Should_Compose_When_ConnectNameIsRenamedOrAlreadyDeclared(
        string links,
        string directive,
        string declaration)
    {
        // arrange
        var schema = $$"""
            {{links}}
            {{declaration}}
            type Query { value: String @{{directive}}(selection: "value") }
            """;

        // act
        var output = Compose(schema);

        // assert
        Assert.Equal(["@fusion__map("], ReadLines(output, "@fusion__map("));
    }

    [Fact]
    public void Translate_Should_Compose_When_FieldReturnsItsParentType()
    {
        // arrange
        const string schema = """
            type Query {
              user: User @connect(http: { GET: "https://example.com/user" }, selection: "id")
            }
            type User {
              id: ID!
              manager: User @connect(http: { GET: "https://example.com/manager/{$this.id}" }, selection: "id")
            }
            """;

        // act
        var output = ComposeCompact(Links + schema);

        // assert
        output.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query
              @fusion__type(schema: USERS_QUERY_USER_0)
              @fusion__type(schema: USERS_USER_MANAGER_0) {
              user: User
                @fusion__field(schema: USERS_QUERY_USER_0)
                @fusion__http(
                  schema: USERS_QUERY_USER_0
                  method: "GET"
                  route: "https://example.com/user{$(\"\")->fusion__apollo_template()}"
                  selection: "{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop(\"id\") }"
                )
            }

            type User
              @fusion__type(schema: USERS_QUERY_USER_0)
              @fusion__type(schema: USERS_USER_MANAGER_0)
              @fusion__lookup(
                schema: USERS_USER_MANAGER_0
                key: "id"
                field: "fusion__lookup_userById(id: ID!): User"
                map: ["id"]
                path: null
                internal: true
              ) {
              id: ID!
                @fusion__field(schema: USERS_QUERY_USER_0)
                @fusion__field(schema: USERS_USER_MANAGER_0)
              manager: User
                @fusion__field(schema: USERS_USER_MANAGER_0)
                @fusion__http(
                  schema: USERS_USER_MANAGER_0
                  method: "GET"
                  route: "https://example.com/manager/{$args.fusion__id->fusion__apollo_template()}"
                  selection: "{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop(\"id\") }"
                  requirements: [{ argument: "fusion__id", map: "id" }]
                )
            }
            """);
    }

    [Fact]
    public void Translate_Should_EmitBuiltInRouterContext_When_OnlyRequestHeadersAreRead()
    {
        // arrange
        const string schema = """
            type Query {
              value: String @connect(http: { GET: "https://example.com/{$request.headers.tenant}" }, selection: "value")
            }
            """;

        // act
        var output = Compose(Links + schema);

        // assert
        Assert.Equal(
            "input fusion__RouterContext @fusion__inaccessible {",
            Assert.Single(ReadLines(output, "input fusion__RouterContext")));
        Assert.Equal(
            """
            route: "https://example.com/{$context.http.request.headers->fusion__apollo_prop(\"tenant\")->fusion__apollo_template()}"
            """,
            Assert.Single(ReadLines(output, "route: \"")));
    }

    [Theory]
    [InlineData(
        """extend schema @link(url: "https://specs.apollo.dev/federation/v2.10", import: ["@context"])""",
        "Schema 'users' uses Apollo connectors and cannot import @context or @fromContext.")]
    [InlineData(
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.10",
          import: [{ name: "@fromContext", as: "@fromCtx" }])
        """,
        "Schema 'users' uses Apollo connectors and cannot import @context or @fromContext.")]
    public void Translate_Should_RejectSchema_When_FederationContextDirectiveIsImported(string link, string message)
    {
        // arrange
        const string schema = """
            type Query { value: String @connect(selection: "value") }
            """;

        // act
        var errors = ComposeErrors(Links + link + '\n' + schema);

        // assert
        var error = Assert.Single(errors);
        Assert.Equal("CONNECT_INVALID_CONNECTOR", error.Code);
        Assert.Equal(message, error.Message);
    }

    [Theory]
    [InlineData(
        """http: { POST: "https://example.com/{$this.id}", body: "$batch.id" }""",
        "An Apollo connector cannot use both $batch and $this.")]
    [InlineData(
        """http: { GET: "https://example.com/{$this.id}" }, entity: false""",
        "An Apollo connector on an object type requires 'http' and cannot specify 'entity: false'.")]
    public void Translate_Should_RejectTypeLevelConnector_When_EntityBindingIsInvalid(string arguments, string message)
    {
        // arrange
        var schema = $$"""
            type Query { user: User @connect(selection: "id") }
            type User @connect({{arguments}}, selection: "id") { id: ID! }
            """;

        // act
        var errors = ComposeErrors(Links + schema);

        // assert
        Assert.Equal(message, Assert.Single(errors).Message);
    }

    [Theory]
    [InlineData("$args.key")]
    [InlineData("$args.'key'")]
    public void Translate_Should_MapLookupToSelectedField_When_ArgumentNameDiffers(string key)
    {
        // arrange
        var schema = $$"""
            type Query {
              user(key: ID!): User @connect(
                http: { GET: "https://example.com/users/{$args.key}" }
                selection: "id: {{key}} name"
                entity: true
              )
            }
            type User { id: ID! name: String }
            """;

        // act
        var output = Compose(Links + schema);

        // assert
        Assert.Equal(["key: \"id\""], ReadLines(output, "key: \""));
        Assert.Equal(["map: [\"id\"]"], ReadLines(output, "map: [\""));
    }

    [Fact]
    public void Translate_Should_ReportTranslationError_When_QuotedArgumentKeyIsNotAName()
    {
        // arrange
        const string schema = """
            type Query { user: String @connect(selection: "$args.'bad-name'") }
            """;

        // act
        var errors = ComposeErrors(Links + schema);

        // assert
        var error = Assert.Single(errors);
        Assert.Equal("CONNECT_INVALID_MAPPING", error.Code);
        Assert.Equal(
            "The Apollo connector argument key 'bad-name' is not a GraphQL name."
            + " (line 1, column 7)",
            error.Message);
    }

    [Theory]
    [InlineData("$batch.id", """map: ["{ id }"]""")]
    [InlineData("$batch { id }", """map: ["{ id }"]""")]
    [InlineData("$batch->map(@.id)", """map: ["{ id }"]""")]
    [InlineData("{ ids: $batch.id names: $batch->map(@.name) }", """map: ["{ id, name }"]""")]
    [InlineData("$batch->as($items)->map($items.id)", """map: ["{ id }"]""")]
    [InlineData("{ ids: $batch.id other: $([])->map(@.other) }", """map: ["{ id }"]""")]
    [InlineData("{ ids: $batch.id other: $([])->as($batch)->map($batch.other) }", """map: ["{ id }"]""")]
    public void Translate_Should_MapEveryBatchKey_When_RequestReadsBatchElements(string body, string map)
    {
        // arrange
        var schema = $$"""
            type Query {
              user: User @connect(http: { GET: "https://example.com/user" }, selection: "id name")
            }
            type User @connect(
              http: { POST: "https://example.com/users", body: "{{body}}" }
              selection: "id name extra"
            ) { id: ID! name: String extra: String }
            """;

        // act
        var output = Compose(Links + schema);

        // assert
        Assert.Equal(["batchArgument: \"batch\""], ReadLines(output, "batchArgument: \""));
        Assert.Equal(map, output.Split('\n').Select(line => line.Trim()).Single(line =>
            line.StartsWith("map: [\"{", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(
        "$batch->filter(@.id->eq('abc'))->map(@.name)",
        """map: ["{ id, name }"]""")]
    [InlineData(
        "$batch->find(@.id->eq('abc')).name",
        """map: ["{ id, name }"]""")]
    [InlineData("$batch->map(@->get('id'))", """map: ["{ id }"]""")]
    [InlineData(
        "{ ids: $batch.id names: $batch->map(@->get('name')) }",
        """map: ["{ id, name }"]""")]
    [InlineData("$batch->get(0)->get('id')", """map: ["{ id }"]""")]
    [InlineData(
        "{ ids: $batch.id unrelated: $([])->filter(@.id)->map(@->get(@.other)) }",
        """map: ["{ id }"]""")]
    [InlineData(
        "{ ids: $batch.id unrelated: $([])->as($batch)->map($batch->get(@.other)) }",
        """map: ["{ id }"]""")]
    public void Translate_Should_MapCompleteBatchKey_When_MethodsReadBatchElements(string body, string map)
    {
        // arrange
        var schema = BatchMethodSchema(body);

        // act
        var output = Compose(Links + schema);

        // assert
        Assert.Equal(map, Assert.Single(ReadLines(output, "map: [\"{")));
    }

    [Fact]
    public void Translate_Should_RejectUnresolvedBatchProperty_When_RequestAlsoReadsAKnownKey()
    {
        // arrange
        var schema = BatchMethodSchema(
            "{ ids: $batch.id values: $batch->map(@->get($env.BATCH_KEY)) }");

        // act
        var errors = ComposeErrors(Links + schema);

        // assert
        var error = Assert.Single(errors);
        Assert.Equal("CONNECT_INVALID_MAPPING", error.Code);
        Assert.Equal(
            "An Apollo batch connector must use a literal property name or numeric index in 'get()'."
            + " (line 1, column 39)",
            error.Message);
    }

    [Theory]
    [InlineData("input fusion__lookup_User_0_key { id: ID }")]
    [InlineData("scalar fusion__lookup_User_0_key")]
    public void Translate_Should_PickFreeKeyTypeName_When_AuthoredTypeUsesTheGeneratedName(
        string authored)
    {
        // arrange
        var schema = $$"""
            type Query { value: String @connect(http: { GET: "https://example.com/a" }, selection: "$") }
            {{authored}}
            type User @connect(
              http: { POST: "https://example.com/users", body: "ids: $batch.id" }
              selection: "id name"
            ) { id: ID! name: String }
            """;

        // act
        var output = Compose(Links + schema);

        // assert
        Assert.Equal(
            "input fusion__lookup_User_0_key_1",
            Assert.Single(ReadLines(output, "input fusion__lookup_User_0_key_1")));
    }

    private static string BatchMethodSchema(string body)
        => $$"""
            type Query {
              user: User @connect(http: { GET: "https://example.com/user" }, selection: "id name")
            }
            type User @connect(
              http: { POST: "https://example.com/users", body: "{{body}}" }
              selection: "id name extra"
            ) { id: ID! name: String extra: String }
            """;

    [Theory]
    [InlineData("v0.1", "URLTemplate")]
    [InlineData("v0.2", "URLTemplate")]
    [InlineData("v0.3", "URLTemplate")]
    [InlineData("v0.4", "URLPathTemplate")]
    public void Translate_Should_BindMissingLinkedTypes_When_ConnectIsPartiallyDeclared(string version, string scalar)
    {
        // arrange
        var schema = $$"""
            extend schema @link(url: "https://specs.apollo.dev/connect/{{version}}", import: ["@connect"])
            directive @connect(http: connect__ConnectHTTP, selection: connect__JSONSelection!) on FIELD_DEFINITION
            input connect__ConnectHTTP { GET: connect__{{scalar}} }
            type Query { value: String @connect(http: { GET: "https://example.com/value" }, selection: "value") }
            """;

        // act
        var output = Compose(schema);

        // assert
        Assert.Equal(
            """
            route: "https://example.com/value{$(\"\")->fusion__apollo_template()}"
            """,
            Assert.Single(ReadLines(output, "route: \"")));
    }

    [Fact]
    public void Translate_Should_AcceptSharedArguments_When_LinkUsesV02()
    {
        // arrange
        const string schema = """
            extend schema @link(url: "https://specs.apollo.dev/connect/v0.2", import: ["@connect"])
            type Query {
              value: String @connect(
                http: { GET: "https://example.com/value" }
                selection: "value"
                isSuccess: "$status"
              )
              local: String @connect(selection: "local")
            }
            """;

        // act
        var output = Compose(schema);

        // assert
        Assert.Equal(["isSuccess: \"$response.status\""], ReadLines(output, "isSuccess: \""));
        Assert.Equal(["@fusion__map("], ReadLines(output, "@fusion__map("));
    }

    [Theory]
    [InlineData("v0.1", "bogus: 1", "bogus")]
    [InlineData("v0.2", "bogus: 1", "bogus")]
    [InlineData("v0.3", "bogus: 1", "bogus")]
    [InlineData("v0.4", "bogus: 1", "bogus")]
    [InlineData("v0.4", "http: { GET: \"https://example.com/value\", bogus: 1 }", "http.bogus")]
    public void Translate_Should_RejectApplication_When_SupportedLinkDoesNotDefineArgument(
        string version,
        string arguments,
        string argument)
    {
        // arrange
        var schema = $$"""
            extend schema @link(url: "https://specs.apollo.dev/connect/{{version}}", import: ["@connect"])
            type Query { value: String @connect(selection: "value", {{arguments}}) }
            """;

        // act
        var errors = ComposeErrors(schema);

        // assert
        Assert.Equal(
            $$"""
            The argument '{{argument}}' on '@connect' at 'Query.value' in schema 'users' is not part of the connect specification.
            """,
            Assert.Single(errors).Message);
    }

    [Fact]
    public void Translate_Should_KeepOnlyOwnedRequirements_When_FieldHasRepeatedConnectors()
    {
        // arrange
        const string schema = """
            type Query {
              user: User @connect(http: { GET: "https://example.com/user" }, selection: "id other")
            }
            type User {
              id: ID!
              other: ID!
              name: String
                @connect(http: { GET: "https://example.com/a/{$this.id}" }, selection: "value")
                @connect(http: { GET: "https://example.com/b/{$this.other}" }, selection: "value")
            }
            """;

        // act
        var output = Compose(Links + schema);

        // assert
        Assert.Equal(
            [
                """requirements: [{ argument: "fusion__id", map: "id" }]""",
                """requirements: [{ argument: "fusion__other", map: "other" }]"""
            ],
            ReadLines(output, "requirements: [{"));
        Assert.Equal(["key: \"id\"", "key: \"other\""], ReadLines(output, "key: \""));
    }

    [Fact]
    public void Translate_Should_KeepAuthoredRequirementOnBothOccurrences_When_ConnectorsAreNative()
    {
        // arrange
        const string schema = """
            type Query {
              user: User @http(route: "https://example.com/user", selection: "{ id }")
            }
            type User {
              id: ID!
              name(id: ID! @require(field: "id")): String
                @http(route: "https://example.com/a/{$args.id}", selection: "value")
                @http(route: "https://example.com/b/{$args.id}", selection: "value")
            }
            """;

        // act
        var output = Compose(schema);

        // assert
        Assert.Equal(
            [
                """requirements: [{ argument: "id", map: "id" }]""",
                """requirements: [{ argument: "id", map: "id" }]"""
            ],
            ReadLines(output, "requirements: [{"));
        Assert.Equal(["key: \"id\"", "key: \"id\""], ReadLines(output, "key: \""));
    }

    [Fact]
    public void Translate_Should_DropRequires_When_ConnectorFieldReadsRequirementThroughThis()
    {
        // arrange
        const string schema = """
            type Query {
              product(id: ID!): Product @connect(
                http: { GET: "https://example.com/products/{$args.id}" }
                selection: "id name"
                entity: true
              )
            }
            type Product @key(fields: "id") {
              id: ID!
              name: String @shareable
              weight: Int @external
              shipping: Int REQUIRES @connect(
                http: { GET: "https://example.com/shipping/{$this.id}/{$this.weight}" }
                selection: "$"
              )
            }
            """;

        // act
        var output = ComposeMixed(
            schema,
            "@requires(fields: \"weight\")",
            "\"@requires\"");

        // assert
        Assert.Equal(ComposeMixed(schema, "", "\"@requires\""), output);
        output.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query
              @fusion__type(schema: OTHER)
              @fusion__type(schema: USERS_PRODUCT_SHIPPING_0)
              @fusion__type(schema: USERS_QUERY_PRODUCT_0) {
              other: String @fusion__field(schema: OTHER)
              product(id: ID! @fusion__inputField(schema: USERS_QUERY_PRODUCT_0)): Product
                @fusion__field(schema: USERS_QUERY_PRODUCT_0)
                @fusion__http(
                  schema: USERS_QUERY_PRODUCT_0
                  method: "GET"
                  route: "https://example.com/products/{$args.id->fusion__apollo_template()}"
                  selection: "{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop(\"id\"), name: $(true)->fusion__apollo_root()->fusion__apollo_prop(\"name\") }"
                )
            }

            type Product
              @fusion__type(schema: OTHER)
              @fusion__type(schema: USERS_PRODUCT_SHIPPING_0)
              @fusion__type(schema: USERS_QUERY_PRODUCT_0)
              @fusion__lookup(
                schema: OTHER
                key: "id"
                field: "fusion__lookup_productById(id: ID!): Product"
                map: ["id"]
                path: null
                internal: true
              )
              @fusion__lookup(
                schema: USERS_PRODUCT_SHIPPING_0
                key: "id"
                field: "fusion__lookup_productById(id: ID!): Product"
                map: ["id"]
                path: null
                internal: true
              )
              @fusion__lookup(
                schema: USERS_QUERY_PRODUCT_0
                key: "id"
                field: "product(id: ID!): Product"
                map: ["id"]
                path: null
                internal: false
              ) {
              id: ID!
                @fusion__field(schema: OTHER)
                @fusion__field(schema: USERS_PRODUCT_SHIPPING_0)
                @fusion__field(schema: USERS_QUERY_PRODUCT_0)
              name: String
                @fusion__field(schema: OTHER)
                @fusion__field(schema: USERS_QUERY_PRODUCT_0)
              shipping: Int
                @fusion__field(schema: USERS_PRODUCT_SHIPPING_0)
                @fusion__http(
                  schema: USERS_PRODUCT_SHIPPING_0
                  method: "GET"
                  route: "https://example.com/shipping/{$args.fusion__id->fusion__apollo_template()}/{$args.fusion__weight->fusion__apollo_template()}"
                  selection: "$(true)->fusion__apollo_root()"
                  requirements: [{ argument: "fusion__id", map: "id" }]
                )
                @fusion__requires(
                  schema: USERS_PRODUCT_SHIPPING_0
                  requirements: "weight"
                  field: "shipping(fusion__weight: Int): Int"
                  map: ["weight"]
                )
              weight: Int @fusion__field(schema: OTHER)
            }
            """);
    }

    [Theory]
    [InlineData("@needs(fields: \"weight\")", "{ name: \"@requires\", as: \"@needs\" }")]
    [InlineData("@federation__requires(fields: \"weight\")", "\"@provides\"")]
    public void Translate_Should_DropRequires_When_ItIsImportedUnderAnotherName(
        string requires,
        string requiresImport)
    {
        // arrange
        const string schema = """
            type Query {
              product(id: ID!): Product @connect(
                http: { GET: "https://example.com/products/{$args.id}" }
                selection: "id name"
                entity: true
              )
            }
            type Product @key(fields: "id") {
              id: ID!
              name: String @shareable
              weight: Int @external
              shipping: Int REQUIRES @connect(
                http: { GET: "https://example.com/shipping/{$this.id}/{$this.weight}" }
                selection: "$"
              )
            }
            """;

        // act
        var output = ComposeMixed(schema, requires, requiresImport);

        // assert
        Assert.Equal(ComposeMixed(schema, "", "\"@requires\""), output);
    }

    [Theory]
    [InlineData("{ name: \"@requires\", as: \"@needs\" }", "", "needs")]
    [InlineData("\"@provides\"", "", "federation__requires")]
    [InlineData(
        "{ name: \"@requires\", as: \"@needs\" }",
        "directive @requires(fields: String!) on FIELD_DEFINITION",
        "needs")]
    public void Translate_Should_RejectDefaultRequires_When_FederationLinkGivesItAnotherName(
        string requiresImport,
        string declaration,
        string requiresName)
    {
        // arrange
        var schema = $$"""
            extend schema @link(
              url: "https://specs.apollo.dev/federation/v2.10"
              import: ["@key", "@external", {{requiresImport}}]
            )
            extend schema @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect"])
            {{declaration}}
            type Query {
              product(id: ID!): Product @connect(
                http: { GET: "https://example.com/products/{$args.id}" }
                selection: "id"
                entity: true
              )
            }
            type Product @key(fields: "id") {
              id: ID!
              weight: Int @external
              shipping: Int @requires(fields: "weight") @connect(
                http: { GET: "https://example.com/shipping/{$this.id}/{$this.weight}" }
                selection: "$"
              )
            }
            """;

        // act
        var errors = ComposeErrors(schema);

        // assert
        var error = Assert.Single(errors);
        Assert.Equal("CONNECT_INVALID_CONNECTOR", error.Code);
        Assert.Equal(
            "The directive '@requires' on 'Product.shipping' is not the federation @requires,"
            + $" which the federation link of schema 'users' names '@{requiresName}'.",
            error.Message);
    }

    [Fact]
    public void Translate_Should_DropRequires_When_ParentConnectorProvidesRequiringField()
    {
        // arrange
        const string schema = """
            type Query {
              product(id: ID!): Product @connect(
                http: { GET: "https://example.com/products/{$args.id}" }
                selection: "id shipping"
                entity: true
              )
            }
            type Product @key(fields: "id") {
              id: ID!
              weight: Int @external
              shipping: Int REQUIRES
            }
            """;

        // act
        var output = ComposeMixed(
            schema,
            "@requires(fields: \"weight\")",
            "\"@requires\"");

        // assert
        Assert.Equal(ComposeMixed(schema, "", "\"@requires\""), output);
        output.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query
              @fusion__type(schema: OTHER)
              @fusion__type(schema: USERS_QUERY_PRODUCT_0) {
              other: String @fusion__field(schema: OTHER)
              product(id: ID! @fusion__inputField(schema: USERS_QUERY_PRODUCT_0)): Product
                @fusion__field(schema: USERS_QUERY_PRODUCT_0)
                @fusion__http(
                  schema: USERS_QUERY_PRODUCT_0
                  method: "GET"
                  route: "https://example.com/products/{$args.id->fusion__apollo_template()}"
                  selection: "{ id: $(true)->fusion__apollo_root()->fusion__apollo_prop(\"id\"), shipping: $(true)->fusion__apollo_root()->fusion__apollo_prop(\"shipping\") }"
                )
            }

            type Product
              @fusion__type(schema: OTHER)
              @fusion__type(schema: USERS_QUERY_PRODUCT_0)
              @fusion__lookup(
                schema: OTHER
                key: "id"
                field: "fusion__lookup_productById(id: ID!): Product"
                map: ["id"]
                path: null
                internal: true
              )
              @fusion__lookup(
                schema: USERS_QUERY_PRODUCT_0
                key: "id"
                field: "product(id: ID!): Product"
                map: ["id"]
                path: null
                internal: false
              ) {
              id: ID!
                @fusion__field(schema: OTHER)
                @fusion__field(schema: USERS_QUERY_PRODUCT_0)
              name: String @fusion__field(schema: OTHER)
              shipping: Int @fusion__field(schema: USERS_QUERY_PRODUCT_0)
              weight: Int @fusion__field(schema: OTHER)
            }
            """);
    }

    private static string ComposeMixed(
        string schema,
        string requires,
        string requiresImport)
    {
        var links = $"""
            extend schema @link(
              url: "https://specs.apollo.dev/federation/v2.10"
              import: ["@key", "@external", {requiresImport}, "@shareable"]
            )
            extend schema @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect"])

            """;
        const string other = """
            extend schema @link(
              url: "https://specs.apollo.dev/federation/v2.10"
              import: ["@key", "@shareable"]
            )
            type Query { other: String }
            type Product @key(fields: "id") {
              id: ID!
              name: String @shareable
              weight: Int @shareable
            }
            """;
        var log = new CompositionLog();
        var result = new SchemaComposer(
            [
                new SourceSchemaText("users", links + schema.Replace("REQUIRES", requires)),
                new SourceSchemaText("other", other)
            ],
            new SchemaComposerOptions { Merger = { AddFusionDefinitions = false } },
            log).Compose();
        Assert.True(result.IsSuccess, string.Join('\n', log.Select(e => e.Message)));
        return result.Value.ToString();
    }

    [Theory]
    [InlineData(Links, "@connect")]
    [InlineData(AliasedConnectLinks, "@rest")]
    public void Translate_Should_FailWithOneError_When_ConnectWithoutHttpIsOnMutationRoot(
        string links,
        string connect)
    {
        // arrange
        var schema =
            $$"""
            type Query {
              ping: Int {{connect}}(http: { GET: "https://example.com/ping" }, selection: "$")
            }
            type Mutation {
              user: UserMutations {{connect}}(selection: "$({})")
            }
            type UserMutations {
              touch: Int {{connect}}(http: { POST: "https://example.com/touch" }, selection: "$")
            }
            """;

        // act
        var errors = ComposeErrors(links + schema);

        // assert
        var error = Assert.Single(errors);
        Assert.Equal(LogEntryCodes.ConnectorMapOnMutationRoot, error.Code);
        Assert.Equal("Mutation.user", error.Coordinate?.ToString());
        Assert.Equal(
            "The Apollo connector on 'Mutation.user' in schema 'users' omits 'http', but a root "
            + "mutation field must be resolved by a call. Declare its fields directly on 'Mutation'.",
            error.Message);
    }

    [Fact]
    public void Translate_Should_NotAdviseDeclaringFields_When_ConnectWithoutHttpReturnsScalar()
    {
        // arrange
        const string schema =
            """
            type Query {
              ping: Int @connect(http: { GET: "https://example.com/ping" }, selection: "$")
            }
            type Mutation {
              count: Int @connect(selection: "$(1)")
            }
            """;

        // act
        var errors = ComposeErrors(Links + schema);

        // assert
        var error = Assert.Single(errors);
        Assert.Equal(LogEntryCodes.ConnectorMapOnMutationRoot, error.Code);
        Assert.Equal(
            "The Apollo connector on 'Mutation.count' in schema 'users' omits 'http', but a root "
            + "mutation field must be resolved by a call. Add 'http' to it, or resolve the field "
            + "with a source schema.",
            error.Message);
    }

    [Theory]
    [InlineData(
        """
        type Mutation {
          user(id: ID!): UserMutations @connect(selection: "$({})")
        }
        type UserMutations {
          touch: Int @connect(http: { POST: "https://example.com/touch" }, selection: "$")
        }
        """,
        "Mutation.user")]
    [InlineData(
        """
        type Mutation {
          users: [UserMutations] @connect(selection: "$([])")
        }
        type UserMutations {
          touch: Int @connect(http: { POST: "https://example.com/touch" }, selection: "$")
        }
        """,
        "Mutation.users")]
    public void Translate_Should_Compose_When_FieldsAreDeclaredOnMutationAsAdvised(
        string mutation,
        string coordinate)
    {
        // arrange
        const string query =
            """
            type Query {
              ping: Int @connect(http: { GET: "https://example.com/ping" }, selection: "$")
            }
            """;
        const string advised =
            """
            type Mutation {
              touch: Int @connect(http: { POST: "https://example.com/touch" }, selection: "$")
            }
            """;

        // act
        var rejected = Assert.Single(ComposeErrors(Links + query + mutation));
        var output = ComposeCompact(Links + query + advised);

        // assert
        Assert.Equal(
            $"The Apollo connector on '{coordinate}' in schema 'users' omits 'http', but a root "
            + "mutation field must be resolved by a call. Declare its fields directly on 'Mutation'.",
            rejected.Message);
        output.MatchInlineSnapshot(
            """
            schema {
              query: Query
              mutation: Mutation
            }

            type Query @fusion__type(schema: USERS_QUERY_PING_0) {
              ping: Int
                @fusion__field(schema: USERS_QUERY_PING_0)
                @fusion__http(
                  schema: USERS_QUERY_PING_0
                  method: "GET"
                  route: "https://example.com/ping{$(\"\")->fusion__apollo_template()}"
                  selection: "$(true)->fusion__apollo_root()"
                )
            }

            type Mutation @fusion__type(schema: USERS_MUTATION_TOUCH_0) {
              touch: Int
                @fusion__field(schema: USERS_MUTATION_TOUCH_0)
                @fusion__http(
                  schema: USERS_MUTATION_TOUCH_0
                  method: "POST"
                  route: "https://example.com/touch{$(\"\")->fusion__apollo_template()}"
                  selection: "$(true)->fusion__apollo_root()"
                )
            }
            """);
    }

    [Fact]
    public void Translate_Should_Compose_When_NestedGroupingFieldsAreDeclaredOnMutationAsAdvised()
    {
        // arrange
        const string query =
            """
            type Query {
              ping: Int @connect(http: { GET: "https://example.com/ping" }, selection: "$")
            }
            """;
        const string nested =
            """
            type Mutation {
              user: UserMutations @connect(selection: "$({})")
            }
            type UserMutations {
              orders: OrderMutations @connect(selection: "$({})")
            }
            type OrderMutations {
              touch: Int @connect(http: { POST: "https://example.com/touch" }, selection: "$")
            }
            """;
        const string firstStep =
            """
            type Mutation {
              orders: OrderMutations @connect(selection: "$({})")
            }
            type OrderMutations {
              touch: Int @connect(http: { POST: "https://example.com/touch" }, selection: "$")
            }
            """;
        const string secondStep =
            """
            type Mutation {
              touch: Int @connect(http: { POST: "https://example.com/touch" }, selection: "$")
            }
            """;

        // act
        var first = Assert.Single(ComposeErrors(Links + query + nested));
        var second = Assert.Single(ComposeErrors(Links + query + firstStep));
        var output = ComposeCompact(Links + query + secondStep);

        // assert
        Assert.Equal(
            "The Apollo connector on 'Mutation.user' in schema 'users' omits 'http', but a root "
            + "mutation field must be resolved by a call. Declare its fields directly on 'Mutation'.",
            first.Message);
        Assert.Equal(
            "The Apollo connector on 'Mutation.orders' in schema 'users' omits 'http', but a root "
            + "mutation field must be resolved by a call. Declare its fields directly on 'Mutation'.",
            second.Message);
        output.MatchInlineSnapshot(
            """
            schema {
              query: Query
              mutation: Mutation
            }

            type Query @fusion__type(schema: USERS_QUERY_PING_0) {
              ping: Int
                @fusion__field(schema: USERS_QUERY_PING_0)
                @fusion__http(
                  schema: USERS_QUERY_PING_0
                  method: "GET"
                  route: "https://example.com/ping{$(\"\")->fusion__apollo_template()}"
                  selection: "$(true)->fusion__apollo_root()"
                )
            }

            type Mutation @fusion__type(schema: USERS_MUTATION_TOUCH_0) {
              touch: Int
                @fusion__field(schema: USERS_MUTATION_TOUCH_0)
                @fusion__http(
                  schema: USERS_MUTATION_TOUCH_0
                  method: "POST"
                  route: "https://example.com/touch{$(\"\")->fusion__apollo_template()}"
                  selection: "$(true)->fusion__apollo_root()"
                )
            }
            """);
    }

    [Fact]
    public void Translate_Should_Compose_When_FieldsWithoutHttpAreGivenHttpAsAdvised()
    {
        // arrange
        const string query =
            """
            type Query {
              ping: Int @connect(http: { GET: "https://example.com/ping" }, selection: "$")
            }
            """;
        const string grouped =
            """
            type Mutation {
              user: UserMutations @connect(selection: "$({})")
            }
            type UserMutations {
              count: Int @connect(selection: "$(1)")
            }
            """;
        const string firstStep =
            """
            type Mutation {
              count: Int @connect(selection: "$(1)")
            }
            """;
        const string secondStep =
            """
            type Mutation {
              count: Int @connect(http: { POST: "https://example.com/count" }, selection: "$")
            }
            """;

        // act
        var first = Assert.Single(ComposeErrors(Links + query + grouped));
        var second = Assert.Single(ComposeErrors(Links + query + firstStep));
        var output = ComposeCompact(Links + query + secondStep);

        // assert
        Assert.Equal(
            "The Apollo connector on 'Mutation.user' in schema 'users' omits 'http', but a root "
            + "mutation field must be resolved by a call. Declare its fields directly on 'Mutation'.",
            first.Message);
        Assert.Equal(
            "The Apollo connector on 'Mutation.count' in schema 'users' omits 'http', but a root "
            + "mutation field must be resolved by a call. Add 'http' to it, or resolve the field "
            + "with a source schema.",
            second.Message);
        output.MatchInlineSnapshot(
            """
            schema {
              query: Query
              mutation: Mutation
            }

            type Query @fusion__type(schema: USERS_QUERY_PING_0) {
              ping: Int
                @fusion__field(schema: USERS_QUERY_PING_0)
                @fusion__http(
                  schema: USERS_QUERY_PING_0
                  method: "GET"
                  route: "https://example.com/ping{$(\"\")->fusion__apollo_template()}"
                  selection: "$(true)->fusion__apollo_root()"
                )
            }

            type Mutation @fusion__type(schema: USERS_MUTATION_COUNT_0) {
              count: Int
                @fusion__field(schema: USERS_MUTATION_COUNT_0)
                @fusion__http(
                  schema: USERS_MUTATION_COUNT_0
                  method: "POST"
                  route: "https://example.com/count{$(\"\")->fusion__apollo_template()}"
                  selection: "$(true)->fusion__apollo_root()"
                )
            }
            """);
    }

    [Fact]
    public void Translate_Should_FailWithOneError_When_ConnectOnQueryFieldProvidesRootMutationField()
    {
        // arrange
        const string schema =
            """
            type Query {
              last: Mutation @connect(http: { GET: "https://example.com/last" }, selection: "ping")
            }
            type Mutation {
              ping: Int @connect(http: { POST: "https://example.com/ping" }, selection: "$")
            }
            """;

        // act
        var errors = ComposeErrors(Links + schema);

        // assert
        var error = Assert.Single(errors);
        Assert.Equal(LogEntryCodes.ConnectorSelectionProvidesMutationField, error.Code);
        Assert.Equal("Query.last", error.Coordinate?.ToString());
        Assert.Equal(
            "The selection of the connector on 'Query.last' in schema 'users' provides the root "
            + "mutation field 'Mutation.ping'. Remove it from the selection; a root mutation field "
            + "must be resolved by its own connector call or by a source schema.",
            error.Message);
    }

    [Fact]
    public void Translate_Should_Compose_When_FieldIsRemovedFromConnectSelectionAsAdvised()
    {
        // arrange
        const string rejectedSchema =
            """
            type Query {
              last: Mutation @connect(http: { GET: "https://example.com/last" }, selection: "ping")
            }
            type Mutation {
              ping: Int @connect(http: { POST: "https://example.com/ping" }, selection: "$")
            }
            """;
        const string schema =
            """
            type Query {
              last: Mutation @connect(http: { GET: "https://example.com/last" }, selection: "$({})")
            }
            type Mutation {
              ping: Int @connect(http: { POST: "https://example.com/ping" }, selection: "$")
            }
            """;

        // act
        var rejected = Assert.Single(ComposeErrors(Links + rejectedSchema));
        var output = ComposeCompact(Links + schema);

        // assert
        Assert.Equal(
            "The selection of the connector on 'Query.last' in schema 'users' provides the root "
            + "mutation field 'Mutation.ping'. Remove it from the selection; a root mutation field "
            + "must be resolved by its own connector call or by a source schema.",
            rejected.Message);
        output.MatchInlineSnapshot(
            """
            schema {
              mutation: Mutation
            }

            type Mutation @fusion__type(schema: USERS_MUTATION_PING_0) {
              ping: Int
                @fusion__field(schema: USERS_MUTATION_PING_0)
                @fusion__http(
                  schema: USERS_MUTATION_PING_0
                  method: "POST"
                  route: "https://example.com/ping{$(\"\")->fusion__apollo_template()}"
                  selection: "$(true)->fusion__apollo_root()"
                )
            }
            """);
    }

    private static IEnumerable<string> ReadLines(string sdl, string prefix)
        => sdl.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith(prefix, StringComparison.Ordinal));

    private static string[] ReadCoordinatesWithLabels(string sdl)
    {
        var entries = new List<string>();

        foreach (var line in sdl.Split('\n').Select(static line => line.Trim()))
        {
            if (line.StartsWith("coordinate: \"", StringComparison.Ordinal))
            {
                entries.Add(line["coordinate: \"".Length..^1]);
            }
            else if (line.StartsWith("label: \"", StringComparison.Ordinal))
            {
                entries[^1] += " " + line["label: \"".Length..^1];
            }
        }

        entries.Sort(StringComparer.Ordinal);
        return [.. entries];
    }

    private static string[] GetFields(string output, string typeName)
        => Utf8GraphQLParser.Parse(output).Definitions
            .OfType<ObjectTypeDefinitionNode>().Single(type => type.Name.Value == typeName)
            .Fields.Select(field => field.Name.Value).ToArray();

    private static string Compose(string schema, params SourceSchemaText[] additionalSchemas)
        => Compose(new SchemaComposerOptions(), schema, additionalSchemas);

    private static string ComposeCompact(string schema)
        => Compose(
            new SchemaComposerOptions { Merger = { AddFusionDefinitions = false } },
            schema,
            []);

    private static string Compose(
        SchemaComposerOptions options,
        string schema,
        SourceSchemaText[] additionalSchemas)
    {
        var log = new CompositionLog();
        var result = new SchemaComposer(
            [new SourceSchemaText("users", schema), .. additionalSchemas],
            options,
            log).Compose();
        Assert.True(result.IsSuccess, string.Join('\n', log.Select(e => e.Message)));
        return result.Value.ToString();
    }

    private static string[] PreprocessHttpSources(string sdl)
    {
        var log = new CompositionLog();
        var schema = new SourceSchemaParser(new SourceSchemaText("users", sdl), log).Parse().Value;
        var schemas = ImmutableSortedSet.Create(
            new SchemaByNameComparer<MutableSchemaDefinition>(), schema);
        var result = new SourceSchemaPreprocessor(schema, schemas, log).Preprocess();
        Assert.True(result.IsSuccess, string.Join('\n', log.Select(e => e.Message)));
        return schema.Directives[WellKnownDirectiveNames.HttpSource]
            .Select(directive => directive.ToString())
            .ToArray();
    }

    private static LogEntry[] ComposeErrors(string schema)
    {
        var log = new CompositionLog();
        var result = new SchemaComposer(
            [new SourceSchemaText("users", schema)], new SchemaComposerOptions(), log).Compose();
        Assert.True(result.IsFailure, result.IsSuccess ? result.Value.ToString() : null);
        return log.Where(entry => entry.Severity == LogSeverity.Error).ToArray();
    }
}
