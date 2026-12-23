using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.RouterContext;
using HotChocolate.Language;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Mapping;

public sealed class MappingPlaceValidatorTests
{
    [Theory]
    [InlineData("<User>.id", null)]
    [InlineData(
        "owner<User>.id",
        "'<User>' is not allowed in '@is' ('A', 'Query.field', 1:7): a type condition must start a map.")]
    [InlineData(
        "id(scope: LOCAL)",
        "'field arguments' is not allowed in '@is' ('A', 'Query.field', 1:4): "
        + "a lookup map cannot pass arguments to a field.")]
    [InlineData(
        "ids->first()",
        "'first()' is not allowed in '@is' ('A', 'Query.field', 1:6): a lookup map cannot call functions.")]
    [InlineData(
        "$tenant.id",
        "'$tenant' is not allowed in '@is' ('A', 'Query.field', 1:1): a lookup map cannot read a context or variable.")]
    public void Validate_Is(string text, string? message)
    {
        // arrange
        var validator = CreateValidator(MappingPlace.Is, "@is", out var log);

        // act
        var valid = validator.Validate(text, template: false);

        // assert
        Assert.Equal(message is null, valid);
        Assert.Equal(message is null ? [] : [message], log.Select(e => e.Message));
    }

    [Theory]
    [InlineData("ids->first()", true, null)]
    [InlineData("ids->filter(x => x.id)->first()", true, null)]
    [InlineData("id ?? $(1)", true, null)]
    [InlineData("$tenant.id", false, null)]
    [InlineData("$context.http.request.headers", true, null)]
    [InlineData("$context.http.{ request }", true, null)]
    [InlineData("$context.http.{ missing: request }", true, null)]
    [InlineData("$context.http.request.headers.{ authorization }", true, null)]
    [InlineData(
        "$context.http.{ missing }",
        true,
        "'missing' is not allowed in '@require' ('A', 'Query.field', 1:17): "
        + "the router context has no field named 'missing' at this path.")]
    [InlineData(
        "$context.http.{ alias: missing }",
        true,
        "'missing' is not allowed in '@require' ('A', 'Query.field', 1:24): "
        + "the router context has no field named 'missing' at this path.")]
    [InlineData("$context.http[{ alias: request }]", true, null)]
    [InlineData("$context.http.{ out: $({ custom: 1 }).{ custom } }", true, null)]
    [InlineData("$context.http.{ out: $([{ custom: 1 }])[{ custom }] }", true, null)]
    [InlineData(
        "$context.http.{ out: $({ custom: 1 }).{ alias: $context.missing } }",
        true,
        "'missing' is not allowed in '@require' ('A', 'Query.field', 1:57): "
        + "the router context has no field named 'missing' at this path.")]
    [InlineData(
        "$context.http[{ alias: missing }]",
        true,
        "'missing' is not allowed in '@require' ('A', 'Query.field', 1:24): "
        + "the router context has no field named 'missing' at this path.")]
    [InlineData(
        "$args.x",
        false,
        "'$args' is not allowed in '@require' ('A', 'Query.field', 1:1): "
        + "a requirement cannot read the field's own arguments.")]
    [InlineData(
        "$context.missing",
        true,
        "'missing' is not allowed in '@require' ('A', 'Query.field', 1:10): "
        + "the router context has no field named 'missing' at this path.")]
    public void Validate_Require(string text, bool extended, string? message)
    {
        // arrange
        var validator = CreateValidator(MappingPlace.Require, "@require", out var log);

        // act
        var valid = validator.Validate(text, template: false);

        // assert
        Assert.Equal(message is null, valid);
        Assert.Equal(extended, validator.UsesExtendedSyntax);
        Assert.Equal(message is null ? [] : [message], log.Select(e => e.Message));
    }

    [Theory]
    [InlineData("/users/{$args.id}", null)]
    [InlineData(
        "/users/\n{$response.status}",
        "'$response' is not allowed in 'route' ('A', 'Query.field', 2:2): the HTTP response is not available here.")]
    [InlineData(
        "/users/{$parent.id}",
        "'$parent' is not allowed in 'route' ('A', 'Query.field', 1:9): "
        + "connector mappings cannot read a parent context.")]
    public void Validate_Request(string text, string? message)
    {
        // arrange
        var validator = CreateValidator(MappingPlace.Request, "route", out var log);

        // act
        var valid = validator.Validate(text, template: true);

        // assert
        Assert.Equal(message is null, valid);
        Assert.Equal(message is null ? [] : [message], log.Select(e => e.Message));
    }

    [Theory]
    [InlineData("$response.status", null)]
    [InlineData("$response.headers.authorization", null)]
    [InlineData("$args.id", null)]
    [InlineData(
        "$response.body",
        "'body' is not allowed in 'selection' ('A', 'Query.field', 1:11): "
        + "$response only exposes 'status' and 'headers'.")]
    [InlineData(
        "ids->fusion__first()",
        "'fusion__first()' is not allowed in 'selection' ('A', 'Query.field', 1:6): "
        + "internal functions cannot be used in authored mappings.")]
    [InlineData(
        "ids->unknown()",
        "'unknown()' is not allowed in 'selection' ('A', 'Query.field', 1:6): the function is not recognized.")]
    public void Validate_Response(string text, string? message)
    {
        // arrange
        var validator = CreateValidator(MappingPlace.Response, "selection", out var log);

        // act
        var valid = validator.Validate(text, template: false);

        // assert
        Assert.Equal(message is null, valid);
        Assert.Equal(message is null ? [] : [message], log.Select(e => e.Message));
    }

    [Theory]
    [InlineData(
        "{ 'b': id }",
        "'b' is not allowed in '@is' ('A', 'Query.field', 1:3): "
        + "a lookup map cannot use quoted keys.")]
    [InlineData(
        "'postal-code'",
        "'postal-code' is not allowed in '@is' ('A', 'Query.field', 1:1): "
        + "a lookup map cannot use quoted keys.")]
    public void Validate_Should_RejectQuotedKey_When_PlaceIsLookup(string text, string message)
    {
        // arrange
        var validator = CreateValidator(MappingPlace.Is, "@is", out var log);

        // act
        var valid = validator.Validate(text, template: false);

        // assert
        Assert.False(valid);
        Assert.True(validator.UsesExtendedSyntax);
        Assert.Equal([message], log.Select(e => e.Message));
    }

    [Theory]
    [InlineData(
        "{ 'b': id }",
        "'b' is not allowed in '@require' ('A', 'Query.field', 1:3): "
        + "a requirement cannot use quoted keys.")]
    [InlineData(
        "address.'postal-code'",
        "'postal-code' is not allowed in '@require' ('A', 'Query.field', 1:9): "
        + "a requirement cannot use quoted keys.")]
    public void Validate_Should_RejectQuotedKey_When_PlaceIsRequirement(string text, string message)
    {
        // arrange
        var validator = CreateValidator(MappingPlace.Require, "@require", out var log);

        // act
        var valid = validator.Validate(text, template: false);

        // assert
        Assert.False(valid);
        Assert.True(validator.UsesExtendedSyntax);
        Assert.Equal([message], log.Select(e => e.Message));
    }

    [Theory]
    [InlineData("{ 'sold-to': $args.soldTo }", null)]
    [InlineData("{ order: { 'sold-to': $args.soldTo } }", null)]
    [InlineData(
        "{ soldTo: $args.'sold-to' }",
        "'sold-to' is not allowed in 'body' ('A', 'Query.field', 1:17): "
        + "a request mapping can quote only output keys.")]
    public void Validate_Should_AllowOnlyQuotedOutputKeys_When_PlaceIsRequest(string text, string? message)
    {
        // arrange
        var validator = CreateValidator(MappingPlace.Request, "body", out var log);

        // act
        var valid = validator.Validate(text, template: false);

        // assert
        Assert.Equal(message is null, valid);
        Assert.Equal(message is null ? [] : [message], log.Select(e => e.Message));
    }

    [Theory]
    [InlineData("{ soldTo: 'sold-to' }")]
    [InlineData("{ 'sold-to': soldTo }")]
    [InlineData("address.'postal-code'")]
    [InlineData("'@odata.count'")]
    [InlineData("$response.headers.'x-request-id'->first()")]
    public void Validate_Should_AllowQuotedKeys_When_PlaceIsResponse(string text)
    {
        // arrange
        var validator = CreateValidator(MappingPlace.Response, "selection", out var log);

        // act
        var valid = validator.Validate(text, template: false);

        // assert
        Assert.True(valid);
        Assert.Empty(log);
    }

    [Theory]
    [InlineData("@is", "{ 'id': id }")]
    [InlineData("@is", "'id'")]
    [InlineData("@require", "{ 'id': id }")]
    [InlineData("@require", "'id'")]
    public void Compose_Should_RejectQuotedKey_When_GraphQLSchemaUsesItInLookupOrRequirement(
        string directive,
        string mapping)
    {
        // arrange
        var schema = new SourceSchemaText("A", $$"""
            type Query {
                product(id: ID! {{directive}}(field: "{{mapping}}")): Product @lookup
            }

            type Product {
                id: ID!
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal("MAPPING_CONSTRUCT_NOT_ALLOWED", Assert.Single(log).Code);
    }

    [Theory]
    [InlineData("id\n?? fallback\n?? other", 2, 1, 3, 1)]
    [InlineData("{ id: $(\"??\") ?? fallback }\r\n?? other", 1, 15, 2, 1)]
    public void Validate_Should_ReportEachCoalescingOperator_AtItsPosition(
        string text, int firstLine, int firstColumn, int secondLine, int secondColumn)
    {
        // arrange
        var validator = CreateValidator(MappingPlace.Is, "@is", out var log);

        // act
        var valid = validator.Validate(text, template: false);

        // assert
        Assert.False(valid);
        Assert.Equal(
            [
                $"'??' is not allowed in '@is' ('A', 'Query.field', {firstLine}:{firstColumn}): "
                + "a lookup map cannot use null coalescing.",
                $"'??' is not allowed in '@is' ('A', 'Query.field', {secondLine}:{secondColumn}): "
                + "a lookup map cannot use null coalescing."
            ],
            log.Where(e => e.Message.StartsWith("'??'", StringComparison.Ordinal))
                .Select(e => e.Message)
                .Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Compose_Should_AcceptExtendedRequire_InGraphQLSourceSchema()
    {
        // arrange
        var schema = new SourceSchemaText("A", """
            type Query {
                field(x: Int @require(field: "$(1)->add(1)")): Int
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
    }

    [Fact]
    public void Compose_Should_PreserveParentDependencies_When_RequireUsesExtendedSyntax()
    {
        // arrange
        var requiring = new SourceSchemaText("A", """
            type Query {
                field(x: Int @require(field: "ids->first() ?? fallback ?? $(1)")): Int
            }
            """);
        var providing = new SourceSchemaText("B", """
            type Query {
                ids: [Int]
                fallback: Int
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([requiring, providing]);

        // assert
        Assert.True(result.IsSuccess, string.Join(Environment.NewLine, log.Select(e => e.Message)));
        Assert.Empty(log);
        var requires = Assert.Single(result.Value.QueryType!.Fields["field"].Directives["fusion__requires"]);
        Assert.Equal("ids fallback", Assert.IsType<StringValueNode>(requires.Arguments["requirements"]).Value);
    }

    [Fact]
    public void Validate_Should_MarkGraphQLSchema_When_RequireUsesExtendedSyntax()
    {
        // arrange
        var schema = CompositionTestHelper.CreateSchemaDefinitions([
            "type Query { field(x: Int @require(field: \"$(1)\")): Int }"
        ]).Single();
        var log = new CompositionLog();
        var routerContext = new RouterContextComposer([schema], null, log).Compose().Value;

        // act
        SourceMappingValidation.Validate(schema, routerContext, connector: false, log);

        // assert
        Assert.Empty(log);
        Assert.Same(RequiresNitroRouter.Instance, schema.Features.Get<RequiresNitroRouter>());
    }

    [Fact]
    public void Compose_Should_RejectResponseContext_InConnectorRoute()
    {
        // arrange
        var schema = new SourceSchemaText("A", """
            type Query {
                field: Int @http(route: "https://example.com/{$response.status}", selection: "value")
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(
            "'$response' is not allowed in 'route' ('A', 'Query.field', 1:22): "
            + "the HTTP response is not available here.",
            Assert.Single(log).Message);
    }

    [Theory]
    [InlineData("id->first()", 1)]
    [InlineData("id->first()->last()", 2)]
    [InlineData("id->filter(x => x->eq(x))", 3)]
    [InlineData("id ?? fallback", 1)]
    [InlineData("$(42)", 1)]
    [InlineData("{ value: id->first() }", 1)]
    [InlineData("{ value: id->first()->last() }", 2)]
    [InlineData("{ value: id->filter(x => x->eq(x)) }", 3)]
    [InlineData("{ value: id ?? fallback }", 1)]
    [InlineData("{ value: $(42) }", 1)]
    public void Compose_Should_ReportPlaceDiagnostics_When_LookupUsesExtendedIs(string mapping, int diagnostics)
    {
        // arrange
        var schema = new SourceSchemaText("A", $$"""
            type Query {
                product(id: ID! @is(field: "{{mapping}}")): Product @lookup
            }

            type Product {
                id: ID!
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(Enumerable.Repeat("MAPPING_CONSTRUCT_NOT_ALLOWED", diagnostics), log.Select(e => e.Code));
    }

    private static MappingPlaceValidator CreateValidator(MappingPlace place, string site, out CompositionLog log)
    {
        log = new CompositionLog();
        var schema = new MutableSchemaDefinition { Name = "A" };
        var routerContext = new RouterContextComposer([schema], null, log).Compose().Value;
        return new MappingPlaceValidator(
            routerContext,
            schema,
            place,
            site,
            new SchemaCoordinate("Query", "field"),
            log.Write,
            translated: false);
    }
}
