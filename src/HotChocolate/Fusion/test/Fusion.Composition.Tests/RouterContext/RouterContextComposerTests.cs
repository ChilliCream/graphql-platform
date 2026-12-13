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
                input ShopContext @routerContext {
                    tenant: String @fromEnvironmentVariable(name: "TENANT")
                    region: String @fromSettings(path: "$.sourceSchemas.orders.region")
                    auth: AuthContext
                }

                input AuthContext {
                    issuer: String @fromRouterContext(path: "$.http.request.headers")
                }
                """
        };

        // act
        var (result, _) = Compose(
            options,
            """
            type Query { orders: [String] }

            input ShopContext @routerContext {
                orderLimit: Int @fromSettings(path: "$.limits.\"max orders\"")
            }
            """,
            """
            type Query { users: [String] }

            input ShopContext @routerContext {
                userHeader: String @fromRouterContext(path: "$.http.request.headers")
                userAuth: AuthContext
            }

            input AuthContext {
                audience: String @fromEnvironmentVariable(name: "AUDIENCE")
            }
            """);

        // assert
        Assert.True(result.IsSuccess);
        Format(GetRouterContext(result.Value)).MatchInlineSnapshot(
            """
            scalars: HttpHeaders
            input fusion__RouterContext
              http: HttpContext @fromHttpContext (built-in)
              tenant: String @fromEnvironmentVariable(TENANT) (gateway)
              region: String @fromSettings($.sourceSchemas.orders.region, root: gateway) (gateway)
              auth: AuthContext (gateway)
              orderLimit: Int @fromSettings($.limits."max orders", root: schema A) (A)
              userHeader: String @fromRouterContext($.http.request.headers) (B)
              userAuth: AuthContext (B)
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
                input ShopContext @routerContext {
                    tenant: String @fromEnvironmentVariable(name: "TENANT")
                }
                """
        };

        // act
        var (result, log) = Compose(
            options,
            """
            type Query { orders: [String] }

            input OtherContext @routerContext {
                tenant: String @fromEnvironmentVariable(name: "OTHER")
            }
            """);

        // assert
        Assert.True(result.IsFailure);
        log.Single().ToString().MatchInlineSnapshot(
            """
            {
              "message": "The router context field 'OtherContext.tenant' is declared by 'gateway' and 'A'.",
              "code": "ROUTER_CONTEXT_FIELD_DECLARED_TWICE",
              "severity": "Error",
              "coordinate": "OtherContext.tenant",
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

            input ShopContext @routerContext {
                tenant: String @fromEnvironmentVariable(name: "TENANT")
            }
            """;

        // act
        var (result, log) = Compose(new SchemaComposerOptions(), schema, schema);

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(
            "The router context field 'ShopContext.tenant' is declared by 'A' and 'B'.",
            log.Single().Message);
    }

    [Fact]
    public void RouterContext_Should_Fail_When_SchemaRedeclaresBuiltInField()
    {
        // arrange
        const string schema =
            """
            type Query { ping: String }

            input ShopContext @routerContext {
                http: String @fromEnvironmentVariable(name: "HTTP")
            }
            """;

        // act
        var (result, log) = Compose(new SchemaComposerOptions(), schema);

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(
            "The router context field 'ShopContext.http' is declared by 'built-in' and 'A'.",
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
                input AuthContext {
                    issuer: String @fromEnvironmentVariable(name: "ISSUER")
                }

                input ShopContext @routerContext {
                    auth: AuthContext
                }
                """
        };

        // act
        var (result, _) = Compose(
            options,
            """
            type Query { orders: [String] }

            input ShopContext @routerContext {
                tenant: String @fromEnvironmentVariable(name: "TENANT")
                order: [OrderContext!]!
            }

            input OrderContext {
                limit: Int @fromSettings(path: "$.limit")
            }
            """);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Equal(
            ["Query", "String"],
            result.Value.Types.AsEnumerable().Select(t => t.Name).Where(n => !n.StartsWith("fusion__")));
        Assert.Equal(
            ["fusion__RouterContext", "HttpContext", "HttpRequest", "AuthContext", "OrderContext"],
            GetRouterContext(result.Value).Types.Select(t => t.Name));
    }

    [Fact]
    public void RouterContext_Should_ComposeDefaultOnly_When_NoSourceSchemaContributes()
    {
        // arrange
        var options = new SchemaComposerOptions();
        const string schema = "type Query { ping: String }";

        // act
        var (result, _) = Compose(options, schema);

        // assert
        Assert.True(result.IsSuccess);
        Format(GetRouterContext(result.Value)).MatchInlineSnapshot(
            """
            scalars: HttpHeaders
            input fusion__RouterContext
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
        // arrange
        const string schema =
            """
            type Query { ping: String }

            input ShopContext @routerContext {
                tenant: String
                    @fromEnvironmentVariable(name: "TENANT")
                    @fromSettings(path: "$.tenant")
            }
            """;

        // act
        var (result, log) = Compose(new SchemaComposerOptions(), schema);

        // assert
        Assert.True(result.IsFailure);
        log.Single().ToString().MatchInlineSnapshot(
            """
            {
              "message": "The router context field 'ShopContext.tenant' has more than one binding directive (@fromEnvironmentVariable, @fromSettings). A field can have at most one binding directive.",
              "code": "ROUTER_CONTEXT_FIELD_MULTIPLE_BINDINGS",
              "severity": "Error",
              "coordinate": "ShopContext.tenant",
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
        // arrange
        var schema =
            $$"""
            type Query { ping: String }

            input ShopContext @routerContext {
                tenant: String @{{directive}}(path: "{{path}}")
            }
            """;

        // act
        var (result, log) = Compose(new SchemaComposerOptions(), schema);

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(
            $"The path '{path}' of the @{directive} directive on the router context field "
            + "'ShopContext.tenant' is invalid. A path is '$' optionally followed by '.name' "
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
        // arrange
        const string schema =
            """
            type Query { ping: String }

            input ShopContext @routerContext {
                tenant: String
            }
            """;

        // act
        var (result, log) = Compose(new SchemaComposerOptions(), schema);

        // assert
        Assert.True(result.IsFailure);
        log.Single().ToString().MatchInlineSnapshot(
            """
            {
              "message": "The router context field 'ShopContext.tenant' has no binding directive. Only a field with a nested router context input type can omit it.",
              "code": "ROUTER_CONTEXT_FIELD_UNBOUND",
              "severity": "Error",
              "coordinate": "ShopContext.tenant",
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
        var options = new SchemaComposerOptions { RouterContextSourceText = "input ShopContext @routerContext {" };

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

    [Fact]
    public void Compose_Should_KeepType_When_UnmarkedInputIsNamedRouterContext()
    {
        // arrange
        const string schema =
            """
            type Query { ping(input: RouterContext): String }
            input RouterContext { message: String }
            """;

        // act
        var (result, log) = Compose(new SchemaComposerOptions(), schema);

        // assert
        Assert.True(result.IsSuccess, string.Join(Environment.NewLine, log));
        var input = Assert.IsType<MutableInputObjectTypeDefinition>(result.Value.Types["RouterContext"]);
        Assert.Equal("message", Assert.Single(input.Fields.AsEnumerable()).Name);
    }

    [Fact]
    public void Compose_Should_UseDifferentRootName_When_AnAuthorUsesTheInternalName()
    {
        // arrange
        const string schema =
            """
            type Query { ping(input: fusion__RouterContext): String }
            input fusion__RouterContext { message: String }
            input ShopContext @routerContext { details: fusion__RouterContext1 }
            input fusion__RouterContext1 {
                label: String @fromEnvironmentVariable(name: "LABEL")
            }
            """;

        // act
        var (result, _) = Compose(new SchemaComposerOptions(), schema);

        // assert
        Assert.True(result.IsSuccess);
        Assert.IsType<MutableInputObjectTypeDefinition>(result.Value.Types["fusion__RouterContext"]);
        var definition = GetRouterContext(result.Value);
        Assert.Equal("fusion__RouterContext2", definition.Root.Name);
        Assert.True(definition.TryGetType("fusion__RouterContext1", out _));
    }

    [Fact]
    public void Compose_Should_MergeFields_When_MarkedTypesHaveDifferentNames()
    {
        // arrange
        const string schema =
            """
            type Query { ping: String }
            input ShopContext @routerContext {
                currency: String @fromEnvironmentVariable(name: "CURRENCY")
            }
            input LocaleContext @routerContext {
                language: String @fromEnvironmentVariable(name: "LANGUAGE")
            }
            """;

        // act
        var (result, _) = Compose(new SchemaComposerOptions(), schema);

        // assert
        Assert.True(result.IsSuccess);
        var definition = GetRouterContext(result.Value);
        Assert.Equal(["http", "currency", "language"], definition.Root.Fields.Select(f => f.Name));
        Assert.Equal(["HttpContext", "HttpRequest"], definition.Types.Skip(1).Select(t => t.Name));
    }

    [Theory]
    [InlineData("type Query { ping(input: [ContextDetails!]!): String }")]
    [InlineData("type Query { ping(input: OtherInput): String } input OtherInput { details: ContextDetails }")]
    [InlineData("type Query { ping: String } directive @other(details: ContextDetails) on FIELD_DEFINITION")]
    public void Compose_Should_ReportError_When_ContextTypeIsSharedWithSchema(string schemaTypes)
    {
        // arrange
        var schema =
            $$"""
            {{schemaTypes}}
            input ShopContext @routerContext { details: ContextDetails }
            input ContextDetails { label: String @fromEnvironmentVariable(name: "LABEL") }
            """;

        // act
        var (result, log) = Compose(new SchemaComposerOptions(), schema);

        // assert
        Assert.True(result.IsFailure);
        var error = Assert.Single(log);
        Assert.Equal("ROUTER_CONTEXT_TYPE_SHARED", error.Code);
        Assert.Equal(
            "The input type 'ContextDetails' in schema 'A' is used by the router context and by the schema itself. Use a separate type for the router context.",
            error.Message);
    }

    [Fact]
    public void Compose_Should_ReportError_When_NestedTypeIsMarked()
    {
        // arrange
        const string schema =
            """
            type Query { ping: String }
            input ShopContext @routerContext { options: ContextOptions }
            input ContextOptions { details: [ContextDetails!]! }
            input ContextDetails @routerContext {
                label: String @fromEnvironmentVariable(name: "LABEL")
            }
            """;

        // act
        var (result, log) = Compose(new SchemaComposerOptions(), schema);

        // assert
        Assert.True(result.IsFailure);
        var error = Assert.Single(log);
        Assert.Equal("ROUTER_CONTEXT_NESTED_ROOT", error.Code);
        Assert.Equal(
            "The input type 'ContextDetails' in schema 'A' is marked @routerContext but is used as the type of router context field 'ContextOptions.details'. Remove the marker.",
            error.Message);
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
