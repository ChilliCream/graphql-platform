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
