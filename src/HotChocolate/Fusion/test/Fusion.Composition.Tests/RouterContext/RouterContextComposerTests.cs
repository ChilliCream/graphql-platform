using System.Text;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Options;
using HotChocolate.Fusion.Results;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.RouterContext;

public sealed class RouterContextComposerTests
{
    [Fact]
    public void RouterContext_Should_MergeDefaultGatewayAndSchemaFields()
    {
        // arrange
        var options = new SchemaComposerOptions
        {
            RouterContextSourceText =
                """
                extend input RouterContext {
                    tenant: String @fromEnvironmentVariable(name: "TENANT")
                    region: String @fromSettings(path: "$.sourceSchemas.orders.region")
                    auth: AuthContext
                }

                input AuthContext @routerContext {
                    issuer: String @fromRouterContext(path: "$.http.request.headers")
                }
                """
        };

        // act
        var (result, _) = Compose(
            options,
            """
            type Query { orders: [String] }

            extend input RouterContext {
                orderLimit: Int @fromSettings(path: "$.limits.\"max orders\"")
            }
            """,
            """
            type Query { users: [String] }

            extend input RouterContext {
                userHeader: String @fromRouterContext(path: "$.http.request.headers")
            }

            extend input AuthContext @routerContext {
                audience: String @fromEnvironmentVariable(name: "AUDIENCE")
            }
            """);

        // assert
        Assert.True(result.IsSuccess);
        Format(GetRouterContext(result.Value)).MatchInlineSnapshot(
            """
            scalars: HttpHeaders
            input RouterContext
              http: HttpContext @fromHttpContext (built-in)
              tenant: String @fromEnvironmentVariable(TENANT) (gateway)
              region: String @fromSettings($.sourceSchemas.orders.region, root: gateway) (gateway)
              auth: AuthContext (gateway)
              orderLimit: Int @fromSettings($.limits."max orders", root: schema A) (A)
              userHeader: String @fromRouterContext($.http.request.headers) (B)
            input HttpContext
              request: HttpRequest (built-in)
            input HttpRequest
              headers: HttpHeaders (built-in)
            input AuthContext
              issuer: String @fromRouterContext($.http.request.headers) (gateway)
              audience: String @fromEnvironmentVariable(AUDIENCE) (B)
            """);
    }

    [Fact]
    public void RouterContext_Should_Fail_When_FieldIsDeclaredTwice()
    {
        // arrange
        var options = new SchemaComposerOptions
        {
            RouterContextSourceText =
                """
                extend input RouterContext {
                    tenant: String @fromEnvironmentVariable(name: "TENANT")
                }
                """
        };

        // act
        var (result, log) = Compose(
            options,
            """
            type Query { orders: [String] }

            extend input RouterContext {
                tenant: String @fromEnvironmentVariable(name: "OTHER")
            }
            """);

        // assert
        Assert.True(result.IsFailure);
        log.Single().ToString().MatchInlineSnapshot(
            """
            {
              "message": "The router context field 'RouterContext.tenant' is declared by 'gateway' and 'A'.",
              "code": "ROUTER_CONTEXT_FIELD_DECLARED_TWICE",
              "severity": "Error",
              "coordinate": "RouterContext.tenant",
              "schema": "A",
              "extensions": {}
            }
            """);
    }

    [Fact]
    public void RouterContext_Should_Fail_When_SourceSchemasDeclareTheSameField()
    {
        // arrange
        const string schema =
            """
            type Query { ping: String }

            extend input RouterContext {
                tenant: String @fromEnvironmentVariable(name: "TENANT")
            }
            """;

        // act
        var (result, log) = Compose(new SchemaComposerOptions(), schema, schema);

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(
            "The router context field 'RouterContext.tenant' is declared by 'A' and 'B'.",
            log.Single().Message);
    }

    [Fact]
    public void RouterContext_Should_Fail_When_SchemaRedeclaresBuiltInField()
    {
        // arrange & act
        var (result, log) = Compose(
            new SchemaComposerOptions(),
            """
            type Query { ping: String }

            extend input RouterContext {
                http: String @fromEnvironmentVariable(name: "HTTP")
            }
            """);

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(
            "The router context field 'RouterContext.http' is declared by 'built-in' and 'A'.",
            log.Single().Message);
    }

    [Fact]
    public void RouterContext_Should_NotAppearInMergedSchema_When_FusionDefinitionsAreDisabled()
    {
        // arrange
        var options = new SchemaComposerOptions
        {
            Merger = { AddFusionDefinitions = false },
            RouterContextSourceText =
                """
                input AuthContext @routerContext {
                    issuer: String @fromEnvironmentVariable(name: "ISSUER")
                }

                extend input RouterContext {
                    auth: AuthContext
                }
                """
        };

        // act
        var (result, _) = Compose(
            options,
            """
            type Query { orders: [String] }

            extend input RouterContext {
                tenant: String @fromEnvironmentVariable(name: "TENANT")
            }

            input OrderContext @routerContext {
                limit: Int @fromSettings(path: "$.limit")
            }
            """);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Equal(
            ["Query", "String"],
            result.Value.Types.AsEnumerable().Select(t => t.Name).Where(n => !n.StartsWith("fusion__")));
        Assert.Equal(
            ["RouterContext", "HttpContext", "HttpRequest", "AuthContext", "OrderContext"],
            GetRouterContext(result.Value).Types.Select(t => t.Name));
    }

    [Fact]
    public void RouterContext_Should_ComposeDefaultOnly_When_NoSourceSchemaContributes()
    {
        // arrange & act
        var (result, _) = Compose(new SchemaComposerOptions(), "type Query { ping: String }");

        // assert
        Assert.True(result.IsSuccess);
        Format(GetRouterContext(result.Value)).MatchInlineSnapshot(
            """
            scalars: HttpHeaders
            input RouterContext
              http: HttpContext @fromHttpContext (built-in)
            input HttpContext
              request: HttpRequest (built-in)
            input HttpRequest
              headers: HttpHeaders (built-in)
            """);
    }

    [Fact]
    public void RouterContext_Should_Fail_When_FieldHasMultipleBindings()
    {
        // arrange & act
        var (result, log) = Compose(
            new SchemaComposerOptions(),
            """
            type Query { ping: String }

            extend input RouterContext {
                tenant: String
                    @fromEnvironmentVariable(name: "TENANT")
                    @fromSettings(path: "$.tenant")
            }
            """);

        // assert
        Assert.True(result.IsFailure);
        log.Single().ToString().MatchInlineSnapshot(
            """
            {
              "message": "The router context field 'RouterContext.tenant' has more than one binding directive (@fromEnvironmentVariable, @fromSettings). A field can have at most one binding directive.",
              "code": "ROUTER_CONTEXT_FIELD_MULTIPLE_BINDINGS",
              "severity": "Error",
              "coordinate": "RouterContext.tenant",
              "member": "tenant",
              "schema": "A",
              "extensions": {}
            }
            """);
    }

    [Theory]
    [InlineData("fromSettings", "tenant")]
    [InlineData("fromSettings", "$.tenant[0]")]
    [InlineData("fromRouterContext", "$.items.*")]
    [InlineData("fromRouterContext", "$..tenant")]
    [InlineData("fromRouterContext", "$.'open")]
    public void RouterContext_Should_Fail_When_PathIsInvalid(string directive, string path)
    {
        // arrange & act
        var (result, log) = Compose(
            new SchemaComposerOptions(),
            $$"""
            type Query { ping: String }

            extend input RouterContext {
                tenant: String @{{directive}}(path: "{{path}}")
            }
            """);

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(
            $"The path '{path}' of the @{directive} directive on the router context field "
            + "'RouterContext.tenant' is invalid. A path is '$' optionally followed by '.name' "
            + "segments, where a segment can be quoted with single or double quotes, and must "
            + "not contain functions, wildcards or indexes.",
            log.Single().Message);
    }

    [Theory]
    [InlineData("$.tenant", true)]
    [InlineData("$.sourceSchemas.orders-api.url", true)]
    [InlineData("$.\"max orders\".limit", true)]
    [InlineData("$.\"quo\\\"te\\\\d\"", true)]
    [InlineData("$", true)]
    [InlineData("$.'max orders'.limit", true)]
    [InlineData("$.'quo\\'te\\\\d'", true)]
    [InlineData("$.'say \"hi\"'", true)]
    [InlineData("$.\"it's\"", true)]
    [InlineData("", false)]
    [InlineData("tenant", false)]
    [InlineData("$tenant", false)]
    [InlineData("$.", false)]
    [InlineData("$.tenant.", false)]
    [InlineData("$..tenant", false)]
    [InlineData("$.1tenant", false)]
    [InlineData("$.tenant[0]", false)]
    [InlineData("$.tenant[*]", false)]
    [InlineData("$.*", false)]
    [InlineData("$.length()", false)]
    [InlineData("$.\"\"", false)]
    [InlineData("$.\"open", false)]
    [InlineData("$.\"bad\\escape\"", false)]
    [InlineData("$.\"quoted\"tail", false)]
    [InlineData("$.''", false)]
    [InlineData("$.'open", false)]
    [InlineData("$.'bad\\escape'", false)]
    [InlineData("$.'quoted'tail", false)]
    [InlineData("$.\"mixed'", false)]
    [InlineData("$.\"escaped\\'quote\"", false)]
    public void IsValid_Should_ValidatePath(string path, bool expected)
    {
        // arrange & act
        var isValid = RouterContextPath.IsValid(path);

        // assert
        Assert.Equal(expected, isValid);
    }

    [Fact]
    public void RouterContext_Should_Fail_When_FieldWithoutBindingIsNotANestedRouterContextType()
    {
        // arrange & act
        var (result, log) = Compose(
            new SchemaComposerOptions(),
            """
            type Query { ping: String }

            extend input RouterContext {
                tenant: String
            }
            """);

        // assert
        Assert.True(result.IsFailure);
        log.Single().ToString().MatchInlineSnapshot(
            """
            {
              "message": "The router context field 'RouterContext.tenant' has no binding directive. Only a field of a nested @routerContext type can omit it.",
              "code": "ROUTER_CONTEXT_FIELD_UNBOUND",
              "severity": "Error",
              "coordinate": "RouterContext.tenant",
              "member": "tenant",
              "schema": "A",
              "extensions": {}
            }
            """);
    }

    [Fact]
    public void RouterContext_Should_Fail_When_GatewayDefinitionsAreInvalidGraphQL()
    {
        // arrange
        var options = new SchemaComposerOptions { RouterContextSourceText = "extend input RouterContext {" };

        // act
        var (result, log) = Compose(options, "type Query { ping: String }");

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal("ROUTER_CONTEXT_INVALID_GRAPHQL", log.Single().Code);
    }

    [Theory]
    [InlineData("args")]
    [InlineData("context")]
    [InlineData("response")]
    public void Compose_Should_Fail_When_ContextNameIsReserved(string name)
    {
        // arrange & act
        var (result, log) = Compose(
            new SchemaComposerOptions(),
            $$"""
            type Query { user: User }

            type User @context(name: "{{name}}") {
                id: ID!
            }
            """);

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(
            $"The @context directive on type 'User' in schema 'A' has the reserved name '{name}'. "
            + "The names 'args', 'context' and 'response' are reserved.",
            log.Single().Message);
    }

    private static (CompositionResult<MutableSchemaDefinition> Result, CompositionLog Log) Compose(
        SchemaComposerOptions options,
        params string[] sourceSchemas)
    {
        var log = new CompositionLog();
        var composer = new SchemaComposer(
            sourceSchemas.Select((text, index) =>
                new SourceSchemaText(((char)('A' + index)).ToString(), text)),
            options,
            log);

        return (composer.Compose(), log);
    }

    private static RouterContextDefinition GetRouterContext(MutableSchemaDefinition schema)
        => Assert.IsType<RouterContextDefinition>(schema.Features.Get<RouterContextDefinition>());

    private static string Format(RouterContextDefinition definition)
    {
        var builder = new StringBuilder();
        builder.Append("scalars: ").Append(string.Join(", ", definition.ScalarNames));

        foreach (var type in definition.Types)
        {
            builder.AppendLine().Append("input ").Append(type.Name);

            foreach (var field in type.Fields)
            {
                builder.AppendLine().Append("  ").Append(field.Name).Append(": ").Append(field.Type);

                if (field.Binding is { } binding)
                {
                    builder.Append(" @").Append(binding.Kind switch
                    {
                        RouterContextBindingKind.Settings =>
                            $"fromSettings({binding.Value}, root: "
                            + $"{(binding.SettingsSourceSchemaName is { } name ? $"schema {name}" : "gateway")})",
                        RouterContextBindingKind.EnvironmentVariable =>
                            $"fromEnvironmentVariable({binding.Value})",
                        RouterContextBindingKind.RouterContext =>
                            $"fromRouterContext({binding.Value})",
                        _ => "fromHttpContext"
                    });
                }

                builder.Append(" (").Append(field.Owner.Name).Append(')');
            }
        }

        return builder.ToString();
    }
}
