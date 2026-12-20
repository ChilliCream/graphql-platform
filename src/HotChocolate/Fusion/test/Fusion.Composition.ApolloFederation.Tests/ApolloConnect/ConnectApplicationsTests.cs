using HotChocolate.Fusion.Logging;
using HotChocolate.Types.Mutable.Serialization;

namespace HotChocolate.Fusion.ApolloConnect;

public sealed class ConnectApplicationsTests
{
    [Fact]
    public void TryRead_Should_ReturnFalse_When_SchemaDoesNotLinkConnect()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            schema @link(url: "https://specs.apollo.dev/federation/v2.10", import: ["@key"]) {
              query: Query
            }

            type Query {
              ping: String
            }
            """);
        var log = new CompositionLog();

        // act
        var found = ConnectLink.TryRead(schema, log, out var link);

        // assert
        Assert.False(found);
        Assert.Null(link);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void TryRead_Should_UseDefaultNames_When_LinkHasNoImport()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            schema @link(url: "https://specs.apollo.dev/connect/v0.3") {
              query: Query
            }

            type Query {
              ping: String
            }
            """);
        var log = new CompositionLog();

        // act
        var found = ConnectLink.TryRead(schema, log, out var link);

        // assert
        Assert.True(found);
        Assert.Equal(ConnectVersion.V03, link!.Version);
        Assert.Equal(["connect"], link.ConnectNames);
        Assert.Equal(["connect__source"], link.SourceNames);
    }

    [Fact]
    public void TryRead_Should_UseNamespace_When_LinkSetsAs()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            schema @link(url: "https://specs.apollo.dev/connect/v0.4", as: "rest") {
              query: Query
            }

            type Query {
              ping: String
            }
            """);
        var log = new CompositionLog();

        // act
        var found = ConnectLink.TryRead(schema, log, out var link);

        // assert
        Assert.True(found);
        Assert.Equal(["rest"], link!.ConnectNames);
        Assert.Equal(["rest__source"], link.SourceNames);
    }

    [Fact]
    public void Read_Should_FindApplications_When_DirectivesAreAliased()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            schema
              @link(
                url: "https://specs.apollo.dev/connect/v0.4"
                import: [{ name: "@connect", as: "@rest" }, { name: "@source", as: "@origin" }]
              )
              @origin(
                name: "api"
                http: {
                  baseURL: "https://api.example.com"
                  headers: [{ name: "Authorization", from: "Authorization" }]
                  path: "$config.prefix"
                  queryParams: "a: $config.a"
                }
                errors: { message: "$.error", extensions: "code: $.code" }
                isSuccess: "$status == 200"
              ) {
              query: Query
            }

            type Query {
              user(id: ID!): User
                @rest(
                  source: "api"
                  id: "user"
                  http: { GET: "/users/{$args.id}", headers: [{ name: "X-Id", value: "a" }] }
                  batch: { maxSize: 20 }
                  selection: "id name"
                  entity: true
                )
            }

            type User
              @rest(source: "api", http: { POST: "/users", body: "$this { id }" }, selection: "name") {
              id: ID!
              name: String
            }
            """);
        var log = new CompositionLog();
        ConnectLink.TryRead(schema, log, out var link);

        // act
        var applications = ConnectApplications.Read(schema, link!, log);

        // assert
        Assert.True(log.IsEmpty);
        Assert.Equal("api", Assert.Single(applications.Sources).Name);
        Assert.Equal(
            ["Query.user", "User"],
            applications.Connectors.Select(c => c.Coordinate.ToString()));
    }

    [Fact]
    public void Read_Should_ReadSource_When_AllArgumentsAreSet()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            schema
              @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@source"])
              @source(
                name: "api"
                http: {
                  baseURL: "https://api.example.com"
                  headers: [{ name: "Authorization", from: "Authorization" }]
                  path: "$config.prefix"
                  queryParams: "a: $config.a"
                }
                errors: { message: "$.error", extensions: "code: $.code" }
                isSuccess: "$status == 200"
              ) {
              query: Query
            }

            type Query {
              ping: String
            }
            """);
        var log = new CompositionLog();
        ConnectLink.TryRead(schema, log, out var link);

        // act
        var applications = ConnectApplications.Read(schema, link!, log);

        // assert
        Assert.True(log.IsEmpty);
        var source = Assert.Single(applications.Sources);
        Assert.Equal(
            ("api", "https://api.example.com", "$status == 200"),
            (source.Name, source.Http!.BaseUrl, source.IsSuccess));
        Assert.Equal(
            [new ConnectHeader("Authorization", "Authorization", null)],
            source.Http.Headers);
        Assert.Equal(new ConnectErrors("$.error", "code: $.code"), source.Errors);
    }

    [Fact]
    public void Read_Should_ReadConnector_When_AppliedToField()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            schema
              @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect"]) {
              query: Query
            }

            type Query {
              user(id: ID!): String
                @connect(
                  source: "api"
                  id: "user"
                  http: { GET: "/users/{$args.id}" }
                  selection: "name"
                  entity: true
                )
            }
            """);
        var log = new CompositionLog();
        ConnectLink.TryRead(schema, log, out var link);

        // act
        var applications = ConnectApplications.Read(schema, link!, log);

        // assert
        var connector = Assert.Single(applications.Connectors);
        Assert.Equal(
            ("Query.user", "api", "user"),
            (connector.Coordinate.ToString(), connector.Source, connector.Id));
        Assert.Equal("/users/{$args.id}", connector.Http!.Url);
        Assert.True(connector.Entity);
    }

    [Fact]
    public void Read_Should_ReadConnector_When_AppliedToType()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            schema
              @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect"]) {
              query: Query
            }

            type Query {
              ping: String
            }

            type User
              @connect(
                http: { POST: "/users", body: "$this { id }" }
                batch: { maxSize: 20 }
                selection: "name"
              ) {
              id: ID!
              name: String
            }
            """);
        var log = new CompositionLog();
        ConnectLink.TryRead(schema, log, out var link);

        // act
        var applications = ConnectApplications.Read(schema, link!, log);

        // assert
        var connector = Assert.Single(applications.Connectors);
        Assert.Equal("User", connector.Coordinate.ToString());
        Assert.Equal(
            (ConnectHttpMethod.Post, "$this { id }"),
            (connector.Http!.Method, connector.Http.Body));
        Assert.Equal(20, connector.Batch!.MaxSize);
        Assert.False(connector.Entity);
    }

    [Fact]
    public void Read_Should_TreatV01AsV02()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            schema @link(url: "https://specs.apollo.dev/connect/v0.1", import: ["@connect"]) {
              query: Query
            }

            type Query {
              ping: String @connect(http: { GET: "https://example.com/ping" }, selection: "$")
            }
            """);
        var log = new CompositionLog();

        // act
        var found = ConnectLink.TryRead(schema, log, out var link);
        var applications = ConnectApplications.Read(schema, link!, log);

        // assert
        Assert.True(found);
        Assert.Equal(ConnectVersion.V02, link!.Version);
        Assert.Single(applications.Connectors);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void Read_Should_AcceptIsSuccess_When_VersionIsV02()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            schema @link(url: "https://specs.apollo.dev/connect/v0.2", import: ["@connect"]) {
              query: Query
            }

            type Query {
              ping: String
                @connect(
                  http: { GET: "https://example.com/ping" }
                  selection: "$"
                  isSuccess: "$status == 201"
                )
            }
            """);
        var log = new CompositionLog();
        ConnectLink.TryRead(schema, log, out var link);

        // act
        var applications = ConnectApplications.Read(schema, link!, log);

        // assert
        Assert.True(log.IsEmpty);
        Assert.Equal("$status == 201", Assert.Single(applications.Connectors).IsSuccess);
    }

    [Fact]
    public void Read_Should_Fail_When_VersionIsV05()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            schema @link(url: "https://specs.apollo.dev/connect/v0.5", import: ["@connect"]) {
              query: Query
            }

            type Query {
              ping: String @connect(http: { GET: "https://example.com/ping" }, selection: "$")
            }
            """);
        var log = new CompositionLog();

        // act
        var found = ConnectLink.TryRead(schema, log, out var link);

        // assert
        Assert.False(found);
        Assert.Null(link);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectVersionNotSupported, entry.Code);
        Assert.Equal(
            "The connect specification version 'v0.5' in schema 'default' is not supported. "
            + "Supported versions are v0.1 to v0.4.",
            entry.Message);
    }

    [Fact]
    public void Read_Should_DropAuthorWrittenDefinitions()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            schema
              @link(
                url: "https://specs.apollo.dev/connect/v0.4"
                as: "kong"
                import: [
                  "@source"
                  { name: "@connect", as: "@rest" }
                  { name: "JSONSelection", as: "Mapping" }
                ]
              ) {
              query: Query
            }

            type Query {
              ping: String @rest(http: { GET: "https://example.com/ping" }, selection: "$")
            }

            directive @rest(
              source: String
              http: kong__ConnectHTTP
              selection: Mapping!
              notChecked: Whatever
            ) repeatable on FIELD_DEFINITION | OBJECT

            directive @source(name: String!, http: kong__SourceHTTP!) repeatable on SCHEMA
            directive @kong__source(name: String!) repeatable on SCHEMA
            directive @kong(selection: Mapping!) repeatable on FIELD_DEFINITION

            input kong__ConnectHTTP {
              GET: URLTemplate
              headers: [HTTPHeaderMapping!]
            }

            input kong__SourceHTTP {
              baseURL: String!
            }

            input HTTPHeaderMapping {
              name: String!
              value: [String!]
            }

            input ConnectBatch {
              maxSize: Int
            }

            scalar Mapping
            scalar URLTemplate
            scalar kong__URLPathTemplate
            """);
        var log = new CompositionLog();
        ConnectLink.TryRead(schema, log, out var link);

        // act
        ConnectApplications.Read(schema, link!, log);

        // assert
        Assert.True(log.IsEmpty);
        schema.ToString().MatchInlineSnapshot(
            """
            schema
              @link(
                url: "https://specs.apollo.dev/connect/v0.4"
                as: "kong"
                import: [
                  "@source"
                  { name: "@connect", as: "@rest" }
                  { name: "JSONSelection", as: "Mapping" }
                ]
              ) {
              query: Query
            }

            type Query {
              ping: String @rest(http: { GET: "https://example.com/ping" }, selection: "$")
            }

            directive @link repeatable on
              | SCHEMA
              | SCALAR
              | OBJECT
              | FIELD_DEFINITION
              | ARGUMENT_DEFINITION
              | INTERFACE
              | UNION
              | ENUM
              | ENUM_VALUE
              | INPUT_OBJECT
              | INPUT_FIELD_DEFINITION
              | DIRECTIVE_DEFINITION
            """);
    }

    [Fact]
    public void Read_Should_AcceptSingleHeaderObjectAndListValue_When_HeadersIsAnObject()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
                schema @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect"]) {
                  query: Query
                }

                type Query {
                  ping: String
                    @connect(
                      http: {
                        GET: "https://example.com/ping"
                        headers: { name: "Accept", value: ["application/json", "text/plain"] }
                      }
                      selection: "$"
                    )
                }
                """);
        var log = new CompositionLog();
        ConnectLink.TryRead(schema, log, out var link);

        // act
        var applications = ConnectApplications.Read(schema, link!, log);

        // assert
        Assert.True(log.IsEmpty);
        var header = Assert.Single(Assert.Single(applications.Connectors).Http!.Headers);
        Assert.Equal(new ConnectHeader("Accept", null, "application/json, text/plain"), header);
    }

    [Fact]
    public void Read_Should_ReportError_When_ArgumentIsUnknown()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
                schema @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect"]) {
                  query: Query
                }

                type Query {
                  ping: String @connect(http: { GET: "https://example.com/ping" }, selection: "$", cache: true)
                }
                """);
        var log = new CompositionLog();
        ConnectLink.TryRead(schema, log, out var link);

        // act
        var applications = ConnectApplications.Read(schema, link!, log);

        // assert
        Assert.Empty(applications.Connectors);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectUnknownArgument, entry.Code);
        Assert.Equal(
            "The argument 'cache' on '@connect' at 'Query.ping' in schema 'default' "
            + "is not part of the connect specification.",
            entry.Message);
    }

    [Fact]
    public void Read_Should_ReportError_When_InputFieldIsUnknown()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            schema
              @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@source"])
              @source(name: "api", http: { baseURL: "https://example.com", timeout: 5 }) {
              query: Query
            }

            type Query {
              ping: String
            }
            """);
        var log = new CompositionLog();
        ConnectLink.TryRead(schema, log, out var link);

        // act
        var applications = ConnectApplications.Read(schema, link!, log);

        // assert
        Assert.Empty(applications.Sources);
        var entry = Assert.Single(log);
        Assert.Equal(
            "The argument 'http.timeout' on '@source' at 'default' in schema 'default' "
            + "is not part of the connect specification.",
            entry.Message);
    }

    [Fact]
    public void Read_Should_ReportError_When_HttpIsNull()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            schema @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect"]) {
              query: Query
            }

            type Query {
              ping: String @connect(http: null, selection: "$")
            }
            """);
        var log = new CompositionLog();
        ConnectLink.TryRead(schema, log, out var link);

        // act
        var applications = ConnectApplications.Read(schema, link!, log);

        // assert
        Assert.Empty(applications.Connectors);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectInvalidArgument, entry.Code);
        Assert.Equal(
            "The argument 'http' on '@connect' at 'Query.ping' in schema 'default' "
            + "has an invalid value.",
            entry.Message);
    }

    [Fact]
    public void Read_Should_ReadConnectorWithoutHttp_When_HttpIsAbsent()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            schema @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect"]) {
              query: Query
            }

            type Query {
              ping: String @connect(selection: "$.value")
            }
            """);
        var log = new CompositionLog();
        ConnectLink.TryRead(schema, log, out var link);

        // act
        var applications = ConnectApplications.Read(schema, link!, log);

        // assert
        Assert.True(log.IsEmpty);
        var connector = Assert.Single(applications.Connectors);
        Assert.Null(connector.Http);
        Assert.Equal("$.value", connector.Selection);
    }

    [Theory]
    [InlineData("http: { GET: \"/a\", POST: \"/b\" }")]
    [InlineData("http: { body: \"$\" }")]
    public void Read_Should_ReportError_When_HttpDoesNotSetExactlyOneMethod(string http)
    {
        // arrange
        var schema = SchemaParser.Parse(
            $$"""
            schema @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect"]) {
              query: Query
            }

            type Query {
              ping: String @connect({{http}}, selection: "$")
            }
            """);
        var log = new CompositionLog();
        ConnectLink.TryRead(schema, log, out var link);

        // act
        var applications = ConnectApplications.Read(schema, link!, log);

        // assert
        Assert.Empty(applications.Connectors);
        var entry = Assert.Single(log);
        Assert.Equal(
            "The argument 'http' on '@connect' at 'Query.ping' in schema 'default' must set "
            + "exactly one of the fields 'GET', 'POST', 'PUT', 'PATCH' and 'DELETE'.",
            entry.Message);
    }
}
