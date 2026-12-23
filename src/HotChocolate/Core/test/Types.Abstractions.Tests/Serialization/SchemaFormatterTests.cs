using System.Text;
using HotChocolate.Language;
using HotChocolate.Types.Mutable;
using HotChocolate.Types.Mutable.Serialization;

namespace HotChocolate.Serialization;

public sealed class SchemaFormatterTests
{
    [Fact]
    public void FormatAsString_Schema_Is_Null_Throws()
    {
        // arrange & act
        void Act() => SchemaFormatter.FormatAsString(null!);

        // assert
        Assert.Throws<ArgumentNullException>(Act);
    }

    [Fact]
    public void FormatAsDocument_Schema_Is_Null_Throws()
    {
        // arrange & act
        void Act() => SchemaFormatter.FormatAsDocument(null!);

        // assert
        Assert.Throws<ArgumentNullException>(Act);
    }

    [Fact]
    public void Format_Should_Run_SpecVersion_Rewriter_After_Document_Formatter()
    {
        // arrange
        const string sdl =
            """
            type Query {
              hello: String
            }
            """;
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        schema.Features.Set<ISchemaDocumentFormatter>(new AppendDirectiveFormatter());

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(
            schema,
            new SchemaFormatterOptions { SpecVersion = GraphQLSpecVersion.October2021 });

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
              hello: String
            }
            """);
    }

    [Fact]
    public void Format_Should_Preserve_PostProcessed_Document_Instance_When_SpecVersion_IsNull()
    {
        // arrange
        const string sdl =
            """
            type Query {
              hello: String
            }
            """;
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        DocumentNode? postProcessedDocument = null;
        schema.Features.Set<ISchemaDocumentFormatter>(
            new CaptureDocumentFormatter(document => postProcessedDocument = document));

        // act
        var result = SchemaFormatter.FormatAsDocument(schema, new SchemaFormatterOptions { SpecVersion = null });

        // assert
        Assert.Same(postProcessedDocument, result);
    }

    [Fact]
    public void Format_Should_Preserve_SemanticNonNull_When_Combined_With_October2021()
    {
        // arrange
        const string sdl =
            """
            type Query {
              value: String!
            }
            """;
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(
            schema,
            new SchemaFormatterOptions
            {
                RewriteToSemanticNonNull = true,
                SpecVersion = GraphQLSpecVersion.October2021
            });

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
              value: String @semanticNonNull
            }

            directive @semanticNonNull(levels: [Int!] = [0]) on FIELD_DEFINITION
            """);
    }

    [Fact]
    public void Format_Single_InputObject_Type()
    {
        // arrange
        const string sdl =
            """
            input Foo {
                field: String
            }

            scalar String
            """;

        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(schema);

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            input Foo {
              field: String
            }
            """);
    }

    [Fact]
    public void Format_Single_InputObject_Type_Spec_Scalars_Do_Not_Need_To_Be_Declared()
    {
        // arrange
        const string sdl =
            """
            input Foo {
                field: String
            }
            """;

        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(schema);

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            input Foo {
              field: String
            }
            """);
    }

    [Fact]
    public void Format_Two_InputObject_Extensions_Into_One()
    {
        // arrange
        const string sdl =
            """
            extend input Foo {
                field1: String
            }

            extend input Foo {
                field2: [String]!
            }

            scalar String
            """;

        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(schema);

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            extend input Foo {
              field1: String
              field2: [String]!
            }
            """);
    }

    [Fact]
    public void Format_Single_Object_Type()
    {
        // arrange
        const string sdl =
            """
            type Foo {
                field: String
            }

            scalar String
            """;

        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(schema);

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            type Foo {
              field: String
            }
            """);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Format_IntrospectionOnlyQuery_OmitsQuery(bool orderTypesByName)
    {
        // arrange
        const string sdl =
            """
            schema {
              query: RootQuery
              mutation: Mutation
            }

            type RootQuery {
              __typename: String
            }

            type Mutation {
              doThing: String
            }
            """;
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        ((MutableObjectTypeDefinition)schema.Types["RootQuery"])
            .Fields["__typename"]
            .IsIntrospectionField = true;

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(
            schema,
            new SchemaFormatterOptions { OrderTypesByName = orderTypesByName });

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            schema {
              mutation: Mutation
            }

            type Mutation {
              doThing: String
            }
            """);
    }

    [Fact]
    public void Format_IntrospectionOnlyQueryWithDescription_OmitsEmptySchemaBlock()
    {
        // arrange
        const string sdl =
            """
            "Schema description."
            schema {
              query: Query
            }

            type Query {
              __typename: String
            }
            """;
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        ((MutableObjectTypeDefinition)schema.Types["Query"])
            .Fields["__typename"]
            .IsIntrospectionField = true;

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(schema);

        // assert
        formattedSdl.MatchInlineSnapshot("");
    }

    [Fact]
    public void Format_QueryWithRealFields_PrintsQuery()
    {
        // arrange
        const string sdl =
            """
            schema {
              query: Query
            }

            type Query {
              __typename: String
              normal: String
              secret: String @inaccessible
            }

            extend type Query {
              extended: String
            }

            directive @inaccessible on FIELD_DEFINITION
            """;
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        ((MutableObjectTypeDefinition)schema.Types["Query"])
            .Fields["__typename"]
            .IsIntrospectionField = true;

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(schema);

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
              extended: String
              normal: String
              secret: String @inaccessible
            }

            directive @inaccessible on FIELD_DEFINITION
            """);
    }

    [Fact]
    public void Format_Two_Object_Extensions_Into_One()
    {
        // arrange
        const string sdl =
            """
            extend type Foo {
                field1: String
            }

            extend type Foo {
                field2: [String]!
            }

            scalar String
            """;

        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(schema);

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            extend type Foo {
              field1: String
              field2: [String]!
            }
            """);
    }

    [Fact]
    public void Format_Object_Type_With_Extension_Of_Same_Name()
    {
        // arrange
        const string sdl =
            """
            type Query {
              product: Product
            }

            type Product {
              id: ID!
              name: String!
            }

            extend type Product {
              price: Float!
            }
            """;
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(schema);

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
              product: Product
            }

            type Product {
              id: ID!
              name: String!
              price: Float!
            }
            """);
    }

    [Fact]
    public void Format_Standalone_Object_Type_Extension_Without_Base_Type()
    {
        // arrange
        const string sdl =
            """
            type Query {
              product: Product
            }

            extend type Product {
              price: Float!
            }
            """;
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(schema);

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
              product: Product
            }

            extend type Product {
              price: Float!
            }
            """);
    }

    [Fact]
    public void Format_Single_Object_Type_Deprecated()
    {
        // arrange
        // the deprecation state is set programmatically, so the formatter synthesizes @deprecated
        const string sdl =
            """
            type Query {
              foo: Foo
            }

            type Foo implements Bar {
              id: ID
            }

            interface Bar {
              id: ID
            }
            """;
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        ((MutableObjectTypeDefinition)schema.Types["Foo"]).DeprecationReason = "Use Bar.";

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(schema);

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
              foo: Foo
            }

            type Foo implements Bar @deprecated(reason: "Use Bar.") {
              id: ID
            }

            interface Bar {
              id: ID
            }
            """);
    }

    [Fact]
    public void Format_Single_Interface_Type()
    {
        // arrange
        const string sdl =
            """
            interface Foo {
                field: String
            }

            scalar String
            """;

        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(schema);

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            interface Foo {
              field: String
            }
            """);
    }

    [Fact]
    public void Format_Two_interface_Extensions_Into_One()
    {
        // arrange
        const string sdl =
            """
            extend interface Foo {
                field1: String
            }

            extend interface Foo {
                field2: [String]!
            }

            scalar String
            """;

        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(schema);

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            extend interface Foo {
              field1: String
              field2: [String]!
            }
            """);
    }

    [Fact]
    public void Format_Directive_Type()
    {
        // arrange
        const string sdl =
            """
            directive @foo on FIELD_DEFINITION
            """;

        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(schema);

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            directive @foo on FIELD_DEFINITION
            """);
    }

    [Fact]
    public void Format_Directive_Type_With_Arguments()
    {
        // arrange
        const string sdl =
            """
            directive @foo(a: String! b: [Foo] c: [Int!]) on FIELD_DEFINITION

            input Foo {
                a: Boolean
            }
            """;

        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(schema);

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            input Foo {
              a: Boolean
            }

            directive @foo(a: String!, b: [Foo], c: [Int!]) on FIELD_DEFINITION
            """);
    }

    [Fact]
    public void Format_Natural_Order()
    {
        // arrange
        const string sdl =
            """
            directive @foo(b: [Foo] c: [Int!] a: String!) on FIELD_DEFINITION

            input Foo {
                a: Boolean
            }

            input Bar {
                a: Boolean
            }
            """;

        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(
            schema,
            new SchemaFormatterOptions { OrderTypesByName = false, OrderFieldsByName = false });

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            directive @foo(b: [Foo], c: [Int!], a: String!) on FIELD_DEFINITION

            input Foo {
              a: Boolean
            }

            input Bar {
              a: Boolean
            }
            """);
    }

    [Fact]
    public void Format_Schema_With_Mutation_Without_Subscription()
    {
        // arrange
        const string sdl =
            """
            type Query {
              foo: Foo
            }

            type Mutation {
              mutate: String
            }

            type Foo implements Bar {
              id: ID!
            }

            interface Bar {
              id: ID!
            }

            type Baz {
              name("some comment" baz: BazInput): String
            }

            union FooOrBaz = Foo | Baz

            input BazInput {
              name: String
            }
            """;
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(schema);

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            schema {
              query: Query
              mutation: Mutation
            }

            type Query {
              foo: Foo
            }

            type Mutation {
              mutate: String
            }

            type Baz {
              name("some comment" baz: BazInput): String
            }

            type Foo implements Bar {
              id: ID!
            }

            interface Bar {
              id: ID!
            }

            union FooOrBaz = Foo | Baz

            input BazInput {
              name: String
            }
            """);
    }

    [Fact]
    public void Format_Schema_With_Applied_Directive_On_Interface_Field()
    {
        // arrange
        const string sdl =
            """
            type Foo implements Bar {
              id: ID!
            }

            interface Bar {
              id: ID! @upper
            }

            type Baz {
              name(baz: BazInput): String
            }

            union FooOrBaz = Foo | Baz

            input BazInput {
              name: String
            }

            directive @upper on FIELD_DEFINITION
            """;
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(schema);

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            type Baz {
              name(baz: BazInput): String
            }

            type Foo implements Bar {
              id: ID!
            }

            interface Bar {
              id: ID! @upper
            }

            union FooOrBaz = Foo | Baz

            input BazInput {
              name: String
            }

            directive @upper on FIELD_DEFINITION
            """);
    }

    [Fact]
    public void Format_Schema_With_Description_Schema_Keyword_Not_Omitted()
    {
        // arrange
        const string sdl =
            """
            "Example schema"
            schema {
                query: Query
                mutation: Mutation
            }

            type Query {
                someField: String
            }

            type Mutation {
                someMutation: String
            }
            """;

        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(schema);

        // assert
        formattedSdl.MatchInlineSnapshot(sdl);
    }

    [Fact]
    public void Format_IncludeInternalDirectives_True_Emits_Internal_Directive_Definition()
    {
        // arrange
        const string sdl =
            """
            type Query {
              foo: String @internalDir
            }

            directive @internalDir on FIELD_DEFINITION
            """;
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        schema.DirectiveDefinitions["internalDir"].IsPublic = false;

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(
            schema,
            new SchemaFormatterOptions { IncludeInternalDirectives = true });

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
              foo: String @internalDir
            }

            directive @internalDir on FIELD_DEFINITION
            """);
    }

    [Fact]
    public void Format_IncludeInternalDirectives_False_Strips_Internal_Directive_Definition()
    {
        // arrange
        const string sdl =
            """
            type Query {
              foo: String @internalDir
            }

            directive @internalDir on FIELD_DEFINITION
            """;
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        schema.DirectiveDefinitions["internalDir"].IsPublic = false;

        // act
        var formattedSdl = SchemaFormatter.FormatAsString(
            schema,
            new SchemaFormatterOptions { IncludeInternalDirectives = false });

        // assert
        formattedSdl.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
              foo: String
            }
            """);
    }

    private sealed class AppendDirectiveFormatter : ISchemaDocumentFormatter
    {
        public DocumentNode Format(ISchemaDefinition schema, DocumentNode schemaDocument)
        {
            var definitions = schemaDocument.Definitions.ToList();
            definitions.Add(
                new DirectiveDefinitionNode(
                    null,
                    new NameNode("onlyOnDirective"),
                    null,
                    false,
                    [],
                    new[] { new NameNode("DIRECTIVE_DEFINITION") }));
            return new DocumentNode(null, definitions);
        }
    }

    private sealed class CaptureDocumentFormatter(Action<DocumentNode> capture)
        : ISchemaDocumentFormatter
    {
        public DocumentNode Format(ISchemaDefinition schema, DocumentNode schemaDocument)
        {
            capture(schemaDocument);
            return schemaDocument;
        }
    }
}
