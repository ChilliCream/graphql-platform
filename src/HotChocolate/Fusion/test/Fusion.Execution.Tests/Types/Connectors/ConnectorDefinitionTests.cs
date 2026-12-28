using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Types;
using HotChocolate.Fusion.Types.Directives;
using HotChocolate.Fusion.Types.Metadata;
using HotChocolate.Language;
using StringValueNode = HotChocolate.Language.StringValueNode;

namespace HotChocolate.Fusion;

public sealed class ConnectorDefinitionTests
{
    [Fact]
    public void Create_Should_ExposeHttpConnector_When_SchemaHasFusionHttp()
    {
        // arrange
        const string schemaText = """
            enum fusion__Schema {
              CRM_USER_ORDERS_0 @fusion__schema_metadata(name: "crm_User_orders_0", kind: "Http", origin: "crm", coordinate: "User.orders#0")
            }
            type Query { user: User }
            type User {
              orders: [Order] @fusion__field(schema: CRM_USER_ORDERS_0)
                @fusion__http(schema: CRM_USER_ORDERS_0, method: "POST", route: "/users/{$args.id}/orders", selection: "items[{ id }]")
            }
            type Order { id: ID! }
            """;

        // act
        var schema = Create(schemaText);
        schema.TryGetConnector("CRM_USER_ORDERS_0", out var connector);

        // assert
        var http = Assert.IsType<HttpConnectorDefinition>(connector);
        Assert.Equal("POST", http.Method);
        Assert.IsType<TemplateExpressionNode>(http.Route.Syntax.Parts[1]);
        Assert.Equal(("items[{ id }]", FieldSelectionMapSyntaxKind.PathListValueSelection),
            (http.Selection.Text, http.Selection.Syntax.Kind));
        Assert.Equal("Http", schema.GetSourceSchemaConnectorKind("CRM_USER_ORDERS_0"));
    }

    [Fact]
    public void Create_Should_ExposeHttpOptions_When_DirectiveHasOptionalArguments()
    {
        // arrange
        const string schemaText = """
            enum fusion__Schema { CRM @fusion__schema_metadata(name: "crm_orders", kind: "Http", origin: "crm", coordinate: "Query.orders#0") }
            type Query {
              orders: Int @fusion__http(
                schema: CRM, method: "POST", route: "/orders", selection: "count", source: "api",
                batchArgument: "ids", batchKey: "id", batchMaxSize: 10,
                body: "{ ids: $args.ids }", requirements: [{ argument: "ids", map: "userIds" }],
                headers: [{ name: "X-Tenant", value: "{$args.tenant}" }]
              )
            }
            """;

        // act
        Create(schemaText).TryGetConnector("crm_orders", out var connector);

        // assert
        var http = Assert.IsType<HttpConnectorDefinition>(connector);
        Assert.Equal(
            ("crm", "Query.orders#0", "api"),
            (http.Origin, http.Coordinate, http.Source));
        Assert.Equal(("ids", "id", 10), (http.BatchArgument, http.BatchKey?.Text, http.BatchMaxSize));
        Assert.Equal("{ ids: $args.ids }", http.Body?.Text);
        Assert.Equal(
            ("ids", "userIds", "X-Tenant", "{$args.tenant}"),
            (http.Requirements[0].Argument,
                http.Requirements[0].Map.Text,
                http.Headers[0].Name,
                http.Headers[0].Value?.Text));
    }

    [Fact]
    public void Create_Should_ExposeCoordinateAndLabel_When_MetadataHasBoth()
    {
        // arrange
        const string schemaText = """
            enum fusion__Schema {
              CRM @fusion__schema_metadata(
                name: "crm_orders",
                kind: "Http",
                origin: "crm",
                coordinate: "Query.orders#1",
                label: "my_orders")
            }
            type Query {
              orders: Int
                @fusion__http(schema: CRM, method: "GET", route: "/orders", selection: "count")
            }
            """;

        // act
        Create(schemaText).TryGetConnector("crm_orders", out var connector);

        // assert
        var http = Assert.IsType<HttpConnectorDefinition>(connector);
        Assert.Equal(
            ("crm", "Query.orders#1", "my_orders"),
            (http.Origin, http.Coordinate, http.Label));
    }

    [Theory]
    [InlineData(
        "@fusion__schema_metadata(name: \"crm_value\", coordinate: \"Query.value#0\")",
        "The 'origin' argument is required on '@fusion__schema_metadata' at 'fusion__Schema.CRM'.")]
    [InlineData(
        "@fusion__schema_metadata(name: \"crm_value\", origin: \"crm\")",
        "The 'coordinate' argument is required on '@fusion__schema_metadata' at 'fusion__Schema.CRM'.")]
    [InlineData(
        "",
        "The 'origin' argument is required on '@fusion__schema_metadata' at 'fusion__Schema.CRM'.")]
    public void Create_Should_ReportSchemaMetadata_When_ConnectorMetadataIsMissing(
        string metadata,
        string message)
    {
        // arrange
        var schemaText = $$"""
            enum fusion__Schema { CRM {{metadata}} }
            type Query {
              value: Int @fusion__http(schema: CRM, method: "GET", route: "/value", selection: "value")
            }
            """;

        // act
        var error = Assert.Throws<DirectiveParserException>(() => Create(schemaText));

        // assert
        Assert.Equal(message, error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Create_Should_ParseQueryParamsPathSegmentsAndIsSuccessAsMappings(bool useHttpSource)
    {
        // arrange
        const string mappings = """
            queryParams: "{ tenant: $context.tenant }",
            pathSegments: "$args.items[id]",
            isSuccess: "$response.status->lt(400)"
            """;
        var schemaText = useHttpSource
            ? $$"""
                schema @fusion__http_source(schema: "crm", name: "api", baseUrl: "https://crm.example.com", {{mappings}}) { query: Query }
                enum fusion__Schema { CRM }
                type Query { value: Int }
                """
            : $$"""
                enum fusion__Schema {
                  CRM @fusion__schema_metadata(
                    name: "crm_value", kind: "Http", origin: "crm", coordinate: "Query.value#0")
                }
                type Query {
                  value: Int @fusion__http(schema: CRM, method: "GET", route: "/value", selection: "value", {{mappings}})
                }
                """;

        // act
        var schema = Create(schemaText);
        (ConnectorMapping<IValueSelectionNode>? QueryParams,
            ConnectorMapping<IValueSelectionNode>? PathSegments,
            ConnectorMapping<IValueSelectionNode>? IsSuccess) options;
        if (useHttpSource)
        {
            var source = schema.GetHttpSource("crm", "api")!;
            options = (source.QueryParams, source.PathSegments, source.IsSuccess);
        }
        else
        {
            schema.TryGetConnector("crm_value", out var connector);
            var http = (HttpConnectorDefinition)connector!;
            options = (http.QueryParams, http.PathSegments, http.IsSuccess);
        }

        // assert
        Assert.Equal(
            ("{ tenant: $context.tenant }", FieldSelectionMapSyntaxKind.ObjectValueSelection),
            ReadMapping(options.QueryParams));
        Assert.Equal(
            ("$args.items[id]", FieldSelectionMapSyntaxKind.PathListValueSelection),
            ReadMapping(options.PathSegments));
        Assert.Equal(
            ("$response.status->lt(400)", FieldSelectionMapSyntaxKind.FunctionCall),
            ReadMapping(options.IsSuccess));

        static (string?, FieldSelectionMapSyntaxKind?) ReadMapping(ConnectorMapping<IValueSelectionNode>? mapping)
            => (mapping?.Text, mapping?.Syntax.Kind);
    }

    [Theory]
    [InlineData("type Result DIRECTIVES { id: ID! }")]
    [InlineData("interface Result DIRECTIVES { id: ID! }")]
    [InlineData("union Result DIRECTIVES = Item")]
    public void Create_Should_ExposeHttpConnector_When_DirectiveIsOnLookupType(string resultType)
    {
        // arrange
        var schemaText = """
            enum fusion__Schema {
              CRM @fusion__schema_metadata(
                name: "crm_lookup", kind: "Http", origin: "crm", coordinate: "Result#0")
            }
            type Query { item: Item }
            type Item { id: ID! }
            """ + "\n" + resultType.Replace("DIRECTIVES", """
            @fusion__lookup(schema: CRM, key: "id", field: "find(id: ID!): Result", map: ["id"], internal: true)
            @fusion__http(schema: CRM, method: "GET", route: "/items/{$args.id}", selection: "{ id }")
            """, StringComparison.Ordinal);

        // act
        Create(schemaText).TryGetConnector("crm_lookup", out var connector);

        // assert
        var http = Assert.IsType<HttpConnectorDefinition>(connector);
        Assert.Equal("/items/{$args.id}", http.Route.Text);
    }

    [Fact]
    public void Create_Should_ExposeMapConnector_When_SchemaHasFusionMap()
    {
        // arrange
        const string schemaText = """
            enum fusion__Schema {
              CRM @fusion__schema_metadata(
                name: "crm_displayName", kind: "Map", origin: "crm", coordinate: "Query.displayName#0")
            }
            type Query {
              displayName: String @fusion__map(
                schema: CRM, selection: "$args.name->unregistered()", requirements: [{ argument: "name", map: "user.name" }]
              )
            }
            """;

        // act
        var schema = Create(schemaText);
        schema.TryGetConnector("crm_displayName", out var connector);

        // assert
        var map = Assert.IsType<MapConnectorDefinition>(connector);
        Assert.Equal("Map", schema.GetSourceSchemaConnectorKind("crm_displayName"));
        Assert.Equal(
            ("crm", "Query.displayName#0", null, "$args.name->unregistered()"),
            (map.Origin, map.Coordinate, map.Label, map.Selection.Text));
        var requirement = Assert.Single(map.Requirements);
        Assert.Equal(("name", "user.name", FieldSelectionMapSyntaxKind.Path),
            (requirement.Argument, requirement.Map.Text, requirement.Map.Syntax.Kind));
    }

    [Fact]
    public void Create_Should_ScopeHttpSourcesByOrigin_When_SourcesShareAName()
    {
        // arrange
        const string schemaText = """
            schema @fusion__http_source(
              schema: "crm", name: "api", baseUrl: "https://{$context.crmHost}", pathSegments: "$([\"v1\"])",
              queryParams: "{ tenant: $context.tenant }", isSuccess: "$response.status->lt(400)",
              headers: [{ name: "X-Tenant", from: "tenant" }], errors: { message: "error.message", extensions: "{ code: error.code }" }
            ) { query: Query }
            extend schema @fusion__http_source(schema: "erp", name: "api", baseUrl: "https://erp.example.com")
            enum fusion__Schema { CRM }
            type Query { value: Int }
            """;

        // act
        var schema = Create(schemaText);
        var crm = schema.GetHttpSource("crm", "api");

        // assert
        Assert.Equal("https://erp.example.com", schema.GetHttpSource("erp", "api")?.BaseUrl.Text);
        Assert.Null(schema.GetHttpSource("missing", "api"));
        Assert.Equal(
            ("https://{$context.crmHost}", "$([\"v1\"])", "{ tenant: $context.tenant }", "$response.status->lt(400)"),
            (crm?.BaseUrl.Text, crm?.PathSegments?.Text, crm?.QueryParams?.Text,
                crm?.IsSuccess?.Text));
        Assert.Equal(("X-Tenant", "tenant"), (crm?.Headers[0].Name, crm?.Headers[0].From));
        Assert.Equal(
            ("error.message", "{ code: error.code }"),
            (crm?.Errors?.Message?.Text, crm?.Errors?.Extensions?.Text));
    }

    [Fact]
    public void Create_Should_ReadRouterContext_When_RootIsFusionRouterContext()
    {
        // arrange
        const string schemaText = """
            enum fusion__Schema { CRM }
            type Query { value: Int }
            input RouterContext @fusion__inaccessible { http: HttpContext @fusion__from_http_context }
            input fusion__RouterContext @fusion__inaccessible { http: HttpContext @fusion__from_http_context }
            input HttpContext @fusion__inaccessible { method: String }
            """;

        // act
        var context = Create(schemaText).RouterContext;

        // assert
        Assert.Equal("fusion__RouterContext", context?.RootType.Name.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Create_Should_ReadRouterContext_When_RootHasNumericSuffix(bool nestedFirst)
    {
        // arrange
        const string schemaText = """
            enum fusion__Schema { CRM }
            type Query { ping: String }
            input fusion__RouterContext { message: String }
            input HttpContext @fusion__inaccessible { method: String }
            """;
        const string root = """
            input fusion__RouterContext2 @fusion__inaccessible {
              details: fusion__RouterContext1 @fusion__inaccessible
              http: HttpContext @fusion__inaccessible @fusion__from_http_context
            }
            """;
        const string nested = """
            input fusion__RouterContext1 @fusion__inaccessible {
              label: String @fusion__inaccessible @fusion__from_environment_variable(name: "LABEL", schema: "crm")
            }
            """;

        // act
        var context = Create(
            nestedFirst ? $"{schemaText}\n{nested}\n{root}" : $"{schemaText}\n{root}\n{nested}").RouterContext;

        // assert
        Assert.Equal("fusion__RouterContext2", context?.RootType.Name.Value);
        Assert.Equal(["HttpContext", "fusion__RouterContext1", "fusion__RouterContext2"],
            context?.InputTypes.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Create_Should_IgnoreOtherCandidates_When_TheyAreTransitivelyNested()
    {
        // arrange
        const string schemaText = """
            enum fusion__Schema { CRM }
            type Query { value: Int }
            input fusion__RouterContext1 @fusion__inaccessible {
              http: HttpContext @fusion__from_http_context
            }
            input fusion__Intermediate @fusion__inaccessible { nested: [fusion__RouterContext1!]! }
            input fusion__RouterContext2 @fusion__inaccessible {
              intermediate: fusion__Intermediate
              http: HttpContext @fusion__from_http_context
            }
            input HttpContext @fusion__inaccessible { method: String }
            """;

        // act
        var context = Create(schemaText).RouterContext;

        // assert
        Assert.Equal("fusion__RouterContext2", context?.RootType.Name.Value);
    }

    [Fact]
    public void Create_Should_NotExposeRouterContext_When_NoCandidateMatches()
    {
        // arrange
        const string schemaText = """
            enum fusion__Schema { CRM }
            type Query { value: Int }
            input RouterContext @fusion__inaccessible { http: HttpContext @fusion__from_http_context }
            input fusion__RouterContext { http: HttpContext @fusion__from_http_context }
            input fusion__RouterContext1x @fusion__inaccessible { http: HttpContext @fusion__from_http_context }
            input fusion__RouterContext2 @fusion__inaccessible { http: HttpContext }
            input fusion__RouterContext3 @fusion__inaccessible { http: String @fusion__from_http_context }
            input HttpContext @fusion__inaccessible { method: String }
            """;

        // act
        var context = Create(schemaText).RouterContext;

        // assert
        Assert.Null(context);
    }

    [Fact]
    public void Create_Should_RejectRouterContext_When_RootsAreUnrelated()
    {
        // arrange
        const string schemaText = """
            enum fusion__Schema { CRM }
            type Query { value: Int }
            input fusion__RouterContext @fusion__inaccessible { http: HttpContext @fusion__from_http_context }
            input fusion__RouterContext1 @fusion__inaccessible { http: HttpContext @fusion__from_http_context }
            input HttpContext @fusion__inaccessible { method: String }
            """;

        // act
        var error = Record.Exception(() => Create(schemaText));

        // assert
        var invalid = Assert.IsType<InvalidOperationException>(error);
        Assert.Equal(
            "The execution schema must have exactly one router context root when router context candidates are present.",
            invalid.Message);
    }

    [Fact]
    public void Create_Should_ExposeOnlyReachableContextTypes_When_SchemaHasRouterContext()
    {
        // arrange
        const string schemaText = """
            enum fusion__Schema { CRM }
            type Query { value: Int }
            input fusion__RouterContext @fusion__inaccessible {
              claims: [Claims!]!
              tenant: String @fusion__from_environment_variable(name: "TENANT")
              limit: Int = 10 @fusion__from_settings(path: "$.limits.default", schema: "crm")
              http: HttpContext @fusion__from_http_context
            }
            input Claims @fusion__inaccessible {
              parent: Claims
              issuer: String @fusion__from_router_context(path: "$.http.request.headers.'x-issuer'")
              visible: Visible
            }
            input HttpContext @fusion__inaccessible { method: String }
            input Unrelated @fusion__inaccessible { value: Int }
            input Visible { value: Int }
            """;

        // act
        var schema = Create(schemaText);
        var context = schema.RouterContext!;

        // assert
        Assert.Equal("fusion__RouterContext", context.RootType.Name.Value);
        Assert.Equal(
            ["Claims", "HttpContext", "fusion__RouterContext"],
            context.InputTypes.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(
            ["fusion__from_environment_variable", "fusion__from_settings", "fusion__from_http_context"],
            context.RootType.Fields.SelectMany(field => field.Directives).Select(binding => binding.Name.Value));
        var binding = Assert.Single(context.InputTypes["Claims"].Fields[1].Directives);
        Assert.Equal(
            ("fusion__from_router_context", "$.http.request.headers.'x-issuer'"),
            (binding.Name.Value, ((StringValueNode)binding.Arguments[0].Value).Value));
    }

    [Fact]
    public void Create_Should_HideRouterContextTypes_When_ListingClientTypes()
    {
        // arrange
        const string schemaText = """
            enum fusion__Schema { CRM }
            type Query { value: Int }
            input fusion__RouterContext @fusion__inaccessible { http: HttpContext @fusion__from_http_context, child: Child }
            input HttpContext @fusion__inaccessible { method: String }
            input Child @fusion__inaccessible { value: Int }
            input Visible { value: Int }
            """;

        // act
        var schema = Create(schemaText);
        var visibleInputs = schema.Types.OfType<FusionInputObjectTypeDefinition>().Select(type => type.Name);

        // assert
        Assert.Equal(["Visible"], visibleInputs);
    }

    [Theory]
    [InlineData(
        "fusion__http",
        "method: \"GET\", route: \"/items/{\", selection: \"id\"",
        "route",
        "Unterminated template expression.")]
    [InlineData(
        "fusion__map",
        "selection: \"id\", requirements: [{ argument: \"id\", map: \"%\" }]",
        "requirements.map",
        "Unexpected character '%'.")]
    public void Create_Should_ReportDirectiveAndField_When_MappingIsInvalid(
        string directive,
        string arguments,
        string argument,
        string message)
    {
        // arrange
        var schemaText = $$"""
            enum fusion__Schema {
              CRM @fusion__schema_metadata(name: "crm_value", origin: "crm", coordinate: "Query.value#0")
            }
            type Query { value: Int @{{directive}}(schema: CRM, {{arguments}}) }
            """;

        // act
        var error = Record.Exception(() => Create(schemaText));

        // assert
        var invalid = Assert.IsType<DirectiveParserException>(error);
        Assert.Equal($"Invalid '{argument}' mapping on '@{directive}' at 'Query.value': {message}", invalid.Message);
    }

    [Fact]
    public void Create_Should_ExposeOnlyReachableInaccessibleScalars_When_SchemaHasRouterContext()
    {
        // arrange
        const string schemaText = """
            enum fusion__Schema { CRM }
            type Query { value: HttpVisible }
            input fusion__RouterContext @fusion__inaccessible { http: HttpContext @fusion__from_http_context }
            input HttpContext @fusion__inaccessible { request: HttpRequest }
            input HttpRequest @fusion__inaccessible { headers: HttpHeaders, visible: HttpVisible }
            scalar HttpHeaders @fusion__inaccessible
            scalar HttpUnrelated @fusion__inaccessible
            scalar HttpVisible
            """;

        // act
        var schema = Create(schemaText);
        var context = schema.RouterContext!;
        var visibleScalars = schema.Types.OfType<FusionScalarTypeDefinition>()
            .Select(type => type.Name)
            .Where(name => name.StartsWith("Http", StringComparison.Ordinal));

        // assert
        var scalar = Assert.Single(context.ScalarTypes);
        Assert.Equal(("HttpHeaders", "HttpHeaders"), (scalar.Key, scalar.Value.Name.Value));
        Assert.Equal(["HttpVisible"], visibleScalars);
    }

    private static FusionSchemaDefinition Create(string schemaText)
        => FusionSchemaDefinition.Create(Utf8GraphQLParser.Parse(schemaText));
}
