using System.Text;
using HotChocolate.Fusion.Logging;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using HotChocolate.Types.Mutable.Serialization;

namespace HotChocolate.Fusion.ApolloConnect;

public sealed class ConnectLinkTests
{
    [Fact]
    public void BindUndeclaredDirectives_Should_DeclareConnectVocabulary_When_DirectivesAreImported()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            extend schema
              @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect", "@source"])
              @source(name: "api", http: { baseURL: "https://example.com" })

            type Query {
              value: ID @connect(source: "api", http: { GET: "/value" }, selection: "$")
            }
            """);

        // act
        ConnectLink.BindUndeclaredDirectives(schema, new CompositionLog());

        // assert
        Print(schema).MatchMarkdownSnapshot();
    }

    [Fact]
    public void BindUndeclaredDirectives_Should_DeclareNamespacedVocabulary_When_LinkHasNoImports()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            extend schema
              @link(url: "https://specs.apollo.dev/connect/v0.4", as: "rest")
              @rest__source(name: "api", http: { baseURL: "https://example.com" })

            type Query {
              value: String @rest(source: "api", http: { GET: "/value" }, selection: "$")
            }
            """);

        // act
        ConnectLink.BindUndeclaredDirectives(schema, new CompositionLog());

        // assert
        Print(schema).MatchMarkdownSnapshot();
    }

    [Fact]
    public void BindUndeclaredDirectives_Should_KeepDeclaredTypes_When_SchemaDeclaresSomeOfThem()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            extend schema
              @link(
                url: "https://specs.apollo.dev/connect/v0.4"
                import: [{ name: "@connect", as: "@get" }, { name: "JSONSelection", as: "Json" }]
              )

            scalar Json

            input connect__HTTPHeaderMapping {
              name: String!
              value: String
            }

            type Query {
              count: Int
              value: Boolean @get(http: { GET: "https://example.com/value" }, selection: "$")
            }
            """);

        // act
        ConnectLink.BindUndeclaredDirectives(schema, new CompositionLog());

        // assert
        Print(schema).MatchMarkdownSnapshot();
    }

    [Fact]
    public void BindUndeclaredDirectives_Should_DeclareMissingInputTypes_When_DirectiveIsDeclared()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            extend schema
              @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect", "@source"])
              @source(name: "api", http: { baseURL: "https://example.com" })

            directive @connect(
              source: String
              http: connect__ConnectHTTP
              batch: connect__ConnectBatch
              selection: connect__JSONSelection!
            ) repeatable on FIELD_DEFINITION | OBJECT

            type Query {
              value: String @connect(source: "api", http: { GET: "/value" }, selection: "$")
            }
            """);

        // act
        ConnectLink.BindUndeclaredDirectives(schema, new CompositionLog());

        // assert
        Print(schema).MatchMarkdownSnapshot();
    }

    [Theory]
    [InlineData(
        "connect__JSONSelection",
        "type connect__JSONSelection { a: String }",
        "Scalar",
        "Object")]
    [InlineData(
        "connect__JSONSelection",
        "interface connect__JSONSelection { a: String }",
        "Scalar",
        "Interface")]
    [InlineData(
        "connect__JSONSelection",
        "union connect__JSONSelection = Query",
        "Scalar",
        "Union")]
    [InlineData("connect__JSONSelection", "enum connect__JSONSelection { A }", "Scalar", "Enum")]
    [InlineData(
        "connect__JSONSelection",
        "input connect__JSONSelection { a: String }",
        "Scalar",
        "InputObject")]
    [InlineData(
        "connect__HTTPHeaderMapping",
        "type connect__HTTPHeaderMapping { a: String }",
        "InputObject",
        "Object")]
    [InlineData(
        "connect__HTTPHeaderMapping",
        "interface connect__HTTPHeaderMapping { a: String }",
        "InputObject",
        "Interface")]
    [InlineData(
        "connect__HTTPHeaderMapping",
        "union connect__HTTPHeaderMapping = Query",
        "InputObject",
        "Union")]
    [InlineData(
        "connect__HTTPHeaderMapping",
        "enum connect__HTTPHeaderMapping { A }",
        "InputObject",
        "Enum")]
    [InlineData(
        "connect__HTTPHeaderMapping",
        "scalar connect__HTTPHeaderMapping",
        "InputObject",
        "Scalar")]
    public void BindUndeclaredDirectives_Should_LogError_When_ConnectTypeIsDeclaredAsAnotherKind(
        string typeName,
        string declaration,
        string expectedKind,
        string actualKind)
    {
        // arrange
        var schema = SchemaParser.Parse(
            $$"""
            extend schema @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect"])

            {{declaration}}

            type Query {
              value: String @connect(http: { GET: "https://example.com/value" }, selection: "$")
            }
            """);
        schema.Name = "users";
        var log = new CompositionLog();

        // act
        ConnectLink.BindUndeclaredDirectives(schema, log);

        // assert
        var entry = Assert.Single(log);
        Assert.Equal("CONNECT_INVALID_CONNECTOR", entry.Code);
        Assert.Equal(LogSeverity.Error, entry.Severity);
        Assert.Equal(new SchemaCoordinate(typeName, ofDirective: false), entry.Coordinate);
        Assert.Same(schema, entry.Schema);
        Assert.Equal(
            $"The connect specification type '{typeName}' in schema 'users' must be of kind "
            + $"'{expectedKind}', but the schema declares it as kind '{actualKind}'.",
            entry.Message);
    }

    [Theory]
    [InlineData("String", "type String { a: Int }", "Object")]
    [InlineData("Int", "interface Int { a: Int }", "Interface")]
    [InlineData("Boolean", "union Boolean = Query", "Union")]
    [InlineData("String", "enum String { A }", "Enum")]
    [InlineData("Int", "input Int { a: Int }", "InputObject")]
    public void BindUndeclaredDirectives_Should_LogError_When_SpecScalarIsDeclaredAsAnotherKind(
        string typeName,
        string declaration,
        string actualKind)
    {
        // arrange
        var schema = SchemaParser.Parse(
            $$"""
            extend schema @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect"])

            {{declaration}}

            type Query {
              value: ID @connect(http: { GET: "https://example.com/value" }, selection: "$")
            }
            """);
        schema.Name = "users";
        var log = new CompositionLog();

        // act
        ConnectLink.BindUndeclaredDirectives(schema, log);

        // assert
        var entry = Assert.Single(log);
        Assert.Equal("CONNECT_INVALID_CONNECTOR", entry.Code);
        Assert.Equal(LogSeverity.Error, entry.Severity);
        Assert.Equal(new SchemaCoordinate(typeName, ofDirective: false), entry.Coordinate);
        Assert.Same(schema, entry.Schema);
        Assert.Equal(
            $"The connect specification type '{typeName}' in schema 'users' must be of kind "
            + $"'Scalar', but the schema declares it as kind '{actualKind}'.",
            entry.Message);
    }

    [Fact]
    public void BindUndeclaredDirectives_Should_LogError_When_ImportedAliasIsDeclaredAsAnotherKind()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            extend schema
              @link(
                url: "https://specs.apollo.dev/connect/v0.4"
                import: ["@connect", { name: "ConnectBatch", as: "Batch" }]
              )

            type Batch { size: Int }

            type Query {
              value: String @connect(http: { GET: "https://example.com/value" }, selection: "$")
            }
            """);
        schema.Name = "users";
        var log = new CompositionLog();

        // act
        ConnectLink.BindUndeclaredDirectives(schema, log);

        // assert
        var entry = Assert.Single(log);
        Assert.Equal("CONNECT_INVALID_CONNECTOR", entry.Code);
        Assert.Equal(LogSeverity.Error, entry.Severity);
        Assert.Equal(new SchemaCoordinate("Batch", ofDirective: false), entry.Coordinate);
        Assert.Same(schema, entry.Schema);
        Assert.Equal(
            "The connect specification type 'Batch' in schema 'users' must be of kind "
            + "'InputObject', but the schema declares it as kind 'Object'.",
            entry.Message);
    }

    [Fact]
    public void BindUndeclaredDirectives_Should_LogEveryError_When_SeveralConnectTypesAreDeclaredAsAnotherKind()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            extend schema @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect"])

            type connect__ConnectHTTP { a: String }
            enum connect__URLTemplate { A }

            type Query {
              value: String @connect(http: { GET: "https://example.com/value" }, selection: "$")
            }
            """);
        schema.Name = "users";
        var log = new CompositionLog();

        // act
        ConnectLink.BindUndeclaredDirectives(schema, log);

        // assert
        Assert.Equal(
            ["connect__ConnectHTTP", "connect__URLTemplate"],
            log.Select(entry => entry.Coordinate?.ToString()).ToArray());
    }

    [Fact]
    public void BindUndeclaredDirectives_Should_BindNothing_When_ConnectTypeIsDeclaredAsAnotherKind()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            extend schema @link(url: "https://specs.apollo.dev/connect/v0.4", import: ["@connect"])

            type connect__JSONSelection { a: String }

            type Query {
              value: String @connect(http: { GET: "https://example.com/value" }, selection: "$")
            }
            """);

        // act
        ConnectLink.BindUndeclaredDirectives(schema, new CompositionLog());

        // assert
        Assert.False(schema.Types.TryGetType("connect__ConnectHTTP", out _));
        Assert.True(schema.DirectiveDefinitions.TryGetDirective("connect", out var connect));
        Assert.IsType<MissingDirectiveDefinition>(connect);
    }

    private static string Print(MutableSchemaDefinition schema)
    {
        var text = new StringBuilder();
        text.AppendLine("Types:");
        foreach (var type in schema.Types)
        {
            var spec = type is MutableScalarTypeDefinition { IsSpecScalar: true } ? " (spec)" : "";
            text.AppendLine($"- {type.Name}: {Describe(type)}{spec}");
        }

        text.AppendLine("Directives:");
        foreach (var directive in schema.DirectiveDefinitions)
        {
            text.AppendLine($"- {directive.Name}: {Describe(directive)}");
        }

        text.AppendLine("References:");
        foreach (var type in schema.Types.OfType<MutableInputObjectTypeDefinition>())
        {
            foreach (var field in type.Fields)
            {
                AppendReference(text, schema, $"{type.Name}.{field.Name}", field.Type);
            }
        }

        foreach (var directive in schema.DirectiveDefinitions)
        {
            foreach (var argument in directive.Arguments)
            {
                AppendReference(text, schema, $"@{directive.Name}({argument.Name})", argument.Type);
            }
        }

        text.AppendLine("Applications:");
        foreach (var directive in schema.Directives)
        {
            text.AppendLine($"- schema @{directive.Name}: {Describe(directive.Definition)}");
        }

        foreach (var type in schema.Types.OfType<MutableComplexTypeDefinition>())
        {
            foreach (var field in type.Fields)
            {
                foreach (var directive in field.Directives)
                {
                    text.AppendLine(
                        $"- {type.Name}.{field.Name} @{directive.Name}: "
                        + Describe(directive.Definition));
                }
            }
        }

        text.AppendLine();
        text.Append(schema.ToString());
        return text.ToString();
    }

    private static string Describe(ITypeDefinition type)
        => type is MissingType ? "missing" : type.Kind.ToString();

    private static string Describe(IDirectiveDefinition directive)
        => directive is MissingDirectiveDefinition ? "missing" : "declared";

    private static void AppendReference(
        StringBuilder text,
        MutableSchemaDefinition schema,
        string owner,
        IType type)
    {
        var namedType = type.NamedType();
        var attached = schema.Types.TryGetType(namedType.Name, out var declared)
            && ReferenceEquals(declared, namedType);
        text.AppendLine(
            $"- {owner}: {type.ToTypeNode()} -> {Describe(namedType)}"
            + (attached ? "" : " (detached)"));
    }
}
