using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Options;
using HotChocolate.Fusion.Results;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion;

public sealed class SourceSchemaMergerRouterContextTests
{
    [Fact]
    public void Merge_Should_WriteRouterContextBindings_When_GatewayAndSourceContribute()
    {
        // arrange
        var options = new SchemaComposerOptions
        {
            RouterContextSourceText =
                """
                input GatewayContext @routerContext {
                    tenant: String @fromEnvironmentVariable(name: "TENANT")
                    limit: Int = 10 @fromSettings(path: "$.limits.default")
                    settings: String @fromSettings(path: "$")
                    claims: ClaimsContext
                }

                input ClaimsContext {
                    issuer: String @fromRouterContext(path: "$.http.request.headers.'x-issuer'")
                }
                """
        };

        // act
        var (result, log) = Compose(
            options,
            """
            type Query { user: String }

            input CrmContext @routerContext {
                crmUrl: String @fromSettings(path: "$.transports.http.url")
            }
            """);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        result.Value.ToString().MatchSnapshot(extension: ".graphql");
    }

    [Fact]
    public void Merge_Should_NotWriteRouterContext_When_OnlyTheBuiltInDefaultExists()
    {
        // arrange & act
        var (result, log) = Compose(new SchemaComposerOptions(), "type Query { user: String }");

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        Assert.Empty(GetRouterContextTypeNames(result.Value));
        Assert.Empty(GetRouterContextDirectiveNames(result.Value));
    }

    [Fact]
    public void Merge_Should_NotWriteRouterContext_When_FusionDefinitionsAreDisabled()
    {
        // arrange
        var options = new SchemaComposerOptions
        {
            Merger = { AddFusionDefinitions = false },
            RouterContextSourceText =
                """
                input GatewayContext @routerContext {
                    tenant: String @fromEnvironmentVariable(name: "TENANT")
                }
                """
        };

        // act
        var (result, log) = Compose(options, "type Query { user: String }");

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        Assert.Empty(GetRouterContextTypeNames(result.Value));
    }

    [Fact]
    public void Merge_Should_WriteBuiltInRouterContext_When_MappingReferencesContext()
    {
        // arrange & act
        var (result, log) = Compose(
            new SchemaComposerOptions(),
            """
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                user(id: ID!): User
                    @lookup
                    @http(
                        source: "crm"
                        route: "/users/{$args.id}"
                        queryParams: "{ tenant: $context.http.request.headers.tenant }"
                        selection: "{ id }"
                    )
            }

            type User {
                id: ID!
            }
            """);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        Assert.Equal(
            ["HttpContext", "HttpHeaders", "HttpRequest", "fusion__RouterContext"],
            GetRouterContextTypeNames(result.Value));
        Assert.Equal(
            [
                "fusion__from_environment_variable",
                "fusion__from_http_context",
                "fusion__from_router_context",
                "fusion__from_settings"
            ],
            GetRouterContextDirectiveNames(result.Value));
    }

    [Fact]
    public void Merge_Should_NotWriteRouterContext_When_MappingOnlyStartsWithContext()
    {
        // arrange & act
        var (result, log) = Compose(
            new SchemaComposerOptions(),
            """
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                user(id: ID!): User
                    @lookup
                    @http(
                        source: "crm"
                        route: "/users/{$args.id}"
                        queryParams: "{ tenant: $args.id ?? $(\"$contextual.tenant\") }"
                        selection: "{ id }"
                    )
            }

            type User {
                id: ID!
            }
            """);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        Assert.Empty(GetRouterContextTypeNames(result.Value));
    }

    [Fact]
    public void Merge_Should_Fail_When_RouterContextTypeClashesWithCompositeSchemaType()
    {
        // arrange
        var options = new SchemaComposerOptions
        {
            RouterContextSourceText =
                """
                input GatewayContext @routerContext {
                    tenant: String @fromEnvironmentVariable(name: "TENANT")
                }
                """
        };

        // act
        var (result, log) = Compose(
            options,
            """
            type Query { request: HttpRequest }

            type HttpRequest { id: ID }
            """);

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(
            "The type 'HttpRequest' is used by the router context and by the composite schema.",
            log.Single().Message);
    }

    [Fact]
    public void Merge_Should_Succeed_When_UnusedRouterContextTypeClashesWithCompositeSchemaType()
    {
        // arrange & act
        var (result, log) = Compose(
            new SchemaComposerOptions(),
            """
            type Query { request: HttpRequest }

            type HttpRequest { id: ID }
            """);

        // assert
        Assert.True(log.IsEmpty);
        Assert.True(result.IsSuccess);
        Assert.Empty(GetRouterContextTypeNames(result.Value));
    }

    private static string[] GetRouterContextTypeNames(MutableSchemaDefinition schema)
        => [.. schema.Types
            .Where(static t => t is MutableInputObjectTypeDefinition or MutableScalarTypeDefinition)
            .Select(static t => t.Name)
            .Where(static n => n is "fusion__RouterContext" or "HttpContext" or "HttpRequest" or "HttpHeaders")
            .Order(StringComparer.Ordinal)];

    private static string[] GetRouterContextDirectiveNames(MutableSchemaDefinition schema)
        => [.. schema.DirectiveDefinitions
            .AsEnumerable()
            .Select(static d => d.Name)
            .Where(static n => n.StartsWith("fusion__from_", StringComparison.Ordinal))
            .Order()];

    private static (CompositionResult<MutableSchemaDefinition> Result, CompositionLog Log) Compose(
        SchemaComposerOptions options,
        params string[] sourceSchemas)
    {
        var log = new CompositionLog();
        var composer = new SchemaComposer(
            sourceSchemas.Select((text, index) =>
                new SourceSchemaText(index == 0 ? "crm" : ((char)('A' + index)).ToString(), text)),
            options,
            log);

        return (composer.Compose(), log);
    }
}
