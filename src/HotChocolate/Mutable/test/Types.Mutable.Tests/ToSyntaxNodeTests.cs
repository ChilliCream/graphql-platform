using System.Text;
using HotChocolate.Language;
using HotChocolate.Types.Mutable.Serialization;

namespace HotChocolate.Types.Mutable;

public sealed class ToSyntaxNodeTests
{
    [Fact]
    public void ObjectType_ToSyntaxNode()
    {
        // arrange
        const string sdl =
            """
            type Foo @example {
                field(argument: Int @example): String @example
            }
            """;

        // act
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        var syntaxNode = ((MutableObjectTypeDefinition)schema.Types["Foo"]).ToSyntaxNode();

        // assert
        Assert.IsType<ObjectTypeDefinitionNode>(syntaxNode);
        syntaxNode.ToString().MatchInlineSnapshot(
            """
            type Foo @example {
                field(argument: Int @example): String @example
            }
            """);
    }

    [Fact]
    public void InterfaceType_ToSyntaxNode()
    {
        // arrange
        const string sdl =
            """
            interface Foo @example {
                field(argument: Int @example): String @example
            }
            """;

        // act
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        var syntaxNode = ((MutableInterfaceTypeDefinition)schema.Types["Foo"]).ToSyntaxNode();

        // assert
        Assert.IsType<InterfaceTypeDefinitionNode>(syntaxNode);
        syntaxNode.ToString().MatchInlineSnapshot(
            """
            interface Foo @example {
                field(argument: Int @example): String @example
            }
            """);
    }

    [Fact]
    public void InputObjectType_ToSyntaxNode()
    {
        // arrange
        const string sdl =
            """
            input Foo @example {
                field: String @example
            }
            """;

        // act
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        var syntaxNode = ((MutableInputObjectTypeDefinition)schema.Types["Foo"]).ToSyntaxNode();

        // assert
        Assert.IsType<InputObjectTypeDefinitionNode>(syntaxNode);
        syntaxNode.ToString().MatchInlineSnapshot(
            """
            input Foo @example {
                field: String @example
            }
            """);
    }

    [Fact]
    public void ScalarType_ToSyntaxNode()
    {
        // arrange
        const string sdl = "scalar String @example";

        // act
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        var syntaxNode = ((MutableScalarTypeDefinition)schema.Types["String"]).ToSyntaxNode();

        // assert
        Assert.IsType<ScalarTypeDefinitionNode>(syntaxNode);
        syntaxNode.ToString().MatchInlineSnapshot("scalar String @example");
    }

    [Fact]
    public void UnionType_ToSyntaxNode()
    {
        // arrange
        const string sdl =
            """
            union Example @example = A | B

            type A { }
            type B { }
            """;

        // act
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        var syntaxNode = ((MutableUnionTypeDefinition)schema.Types["Example"]).ToSyntaxNode();

        // assert
        Assert.IsType<UnionTypeDefinitionNode>(syntaxNode);
        syntaxNode.ToString().MatchInlineSnapshot("union Example @example = A | B");
    }

    [Fact]
    public void EnumType_ToSyntaxNode()
    {
        // arrange
        const string sdl =
            """
            enum Example @example {
                A @example
            }
            """;

        // act
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        var syntaxNode = ((MutableEnumTypeDefinition)schema.Types["Example"]).ToSyntaxNode();

        // assert
        Assert.IsType<EnumTypeDefinitionNode>(syntaxNode);
        syntaxNode.ToString().MatchInlineSnapshot(
            """
            enum Example @example {
                A @example
            }
            """);
    }

    [Fact]
    public void EnumValue_ToSyntaxNode()
    {
        // arrange
        const string sdl =
            """
            enum Example {
                A @example
            }
            """;

        // act
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        var syntaxNode = ((MutableEnumTypeDefinition)schema.Types["Example"]).Values["A"].ToSyntaxNode();

        // assert
        Assert.IsType<EnumValueDefinitionNode>(syntaxNode);
        syntaxNode.ToString().MatchInlineSnapshot("A @example");
    }

    [Fact]
    public void DirectiveType_ToSyntaxNode()
    {
        // arrange
        const string sdl = "directive @example(argument: Int) on FIELD";

        // act
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        var syntaxNode = schema.DirectiveDefinitions["example"].ToSyntaxNode();

        // assert
        Assert.IsType<DirectiveDefinitionNode>(syntaxNode);
        syntaxNode.ToString().MatchInlineSnapshot("directive @example(argument: Int) on FIELD");
    }

    [Fact]
    public void DirectiveType_With_Directives_ToSyntaxNode()
    {
        // arrange
        const string sdl =
            """
            directive @meta(value: String) on DIRECTIVE_DEFINITION

            directive @foo @meta(value: "a") on FIELD
            """;

        // act
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        var syntaxNode = schema.DirectiveDefinitions["foo"].ToSyntaxNode();

        // assert
        Assert.IsType<DirectiveDefinitionNode>(syntaxNode);
        syntaxNode.ToString().MatchInlineSnapshot(
            """
            directive @foo @meta(value: "a") on FIELD
            """);
    }

    [Fact]
    public void DirectiveType_Deprecated_ToSyntaxNode()
    {
        // arrange
        // the deprecation state is set programmatically, so the formatter synthesizes @deprecated
        var directiveDefinition = new MutableDirectiveDefinition("foo")
        {
            Locations = DirectiveLocation.Object,
            DeprecationReason = "Use bar"
        };

        // act
        var syntaxNode = directiveDefinition.ToSyntaxNode();

        // assert
        syntaxNode.ToString().MatchInlineSnapshot(
            """
            directive @foo @deprecated(reason: "Use bar") on OBJECT
            """);
    }

    [Fact]
    public void DirectiveType_Deprecated_ToSyntaxNode_Should_OmitTheReasonArgument_When_ReasonIsTheDefault()
    {
        // arrange
        var directiveDefinition = new MutableDirectiveDefinition("foo")
        {
            Locations = DirectiveLocation.Object,
            DeprecationReason = DirectiveNames.Deprecated.Arguments.DefaultReason
        };

        // act
        var syntaxNode = directiveDefinition.ToSyntaxNode();

        // assert
        syntaxNode.ToString().MatchInlineSnapshot(
            """
            directive @foo @deprecated on OBJECT
            """);
    }

    [Fact]
    public void ObjectType_Deprecated_ToSyntaxNode_Should_PrintDeprecatedOnce_When_SchemaIsParsed()
    {
        // arrange
        const string sdl =
            """
            type Foo {
                field(argument: Int @deprecated(reason: "Use argument2")): String @deprecated
            }
            """;

        // act
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        var syntaxNode = ((MutableObjectTypeDefinition)schema.Types["Foo"]).ToSyntaxNode();

        // assert
        syntaxNode.ToString().MatchInlineSnapshot(
            """
            type Foo {
                field(argument: Int @deprecated(reason: "Use argument2")): String @deprecated
            }
            """);
    }

    [Fact]
    public void InputField_Deprecated_ToSyntaxNode_Should_PrintDeprecatedOnce_When_SchemaIsParsed()
    {
        // arrange
        const string sdl =
            """
            input Foo {
                field: String @deprecated
            }
            """;

        // act
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        var syntaxNode = ((MutableInputObjectTypeDefinition)schema.Types["Foo"]).Fields["field"].ToSyntaxNode();

        // assert
        syntaxNode.ToString().MatchInlineSnapshot("field: String @deprecated");
    }

    [Fact]
    public void EnumValue_Deprecated_ToSyntaxNode_Should_PrintDeprecatedOnce_When_SchemaIsParsed()
    {
        // arrange
        const string sdl =
            """
            enum Example {
                A @deprecated(reason: "Use B")
                B
            }
            """;

        // act
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        var syntaxNode = ((MutableEnumTypeDefinition)schema.Types["Example"]).Values["A"].ToSyntaxNode();

        // assert
        syntaxNode.ToString().MatchInlineSnapshot("""A @deprecated(reason: "Use B")""");
    }

    [Fact]
    public void ArgumentAssignment_ToSyntaxNode()
    {
        // arrange
        const string sdl =
            """
            type Foo {
                field: String @example(argument: 123)
            }

            directive @example(argument: Int) on FIELD
            """;

        // act
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        var syntaxNode =
            ((MutableObjectTypeDefinition)schema.Types["Foo"])
            .Fields["field"].Directives["example"].First().Arguments[0].ToSyntaxNode();

        // assert
        Assert.IsType<ArgumentNode>(syntaxNode);
        syntaxNode.ToString().MatchInlineSnapshot("argument: 123");
    }

    [Fact]
    public void OutputField_ToSyntaxNode()
    {
        // arrange
        const string sdl =
            """
            type Foo {
                field(argument: Int @example): String @example
            }
            """;

        // act
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        var syntaxNode = ((MutableObjectTypeDefinition)schema.Types["Foo"]).Fields["field"].ToSyntaxNode();

        // assert
        Assert.IsType<FieldDefinitionNode>(syntaxNode);
        syntaxNode.ToString().MatchInlineSnapshot("field(argument: Int @example): String @example");
    }

    [Fact]
    public void InputField_ToSyntaxNode()
    {
        // arrange
        const string sdl =
            """
            input Foo {
                field: String @example
            }
            """;

        // act
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        var syntaxNode = ((MutableInputObjectTypeDefinition)schema.Types["Foo"]).Fields["field"].ToSyntaxNode();

        // assert
        Assert.IsType<InputValueDefinitionNode>(syntaxNode);
        syntaxNode.ToString().MatchInlineSnapshot("field: String @example");
    }

    [Fact]
    public void ListType_ToSyntaxNode()
    {
        // arrange
        const string sdl =
            """
            input Foo {
                field: [String]
            }
            """;

        // act
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        var syntaxNode = ((ListType)((MutableInputObjectTypeDefinition)schema.Types["Foo"]).Fields["field"].Type).ToSyntaxNode();

        // assert
        Assert.IsType<ListTypeNode>(syntaxNode);
        syntaxNode.ToString().MatchInlineSnapshot("[String]");
    }

    [Fact]
    public void NonNullType_ToSyntaxNode()
    {
        // arrange
        const string sdl =
            """
            input Foo {
                field: [String]!
            }
            """;

        // act
        var schema = SchemaParser.Parse(Encoding.UTF8.GetBytes(sdl));
        var syntaxNode = ((NonNullType)((MutableInputObjectTypeDefinition)schema.Types["Foo"]).Fields["field"].Type).ToSyntaxNode();

        // assert
        Assert.IsType<NonNullTypeNode>(syntaxNode);
        syntaxNode.ToString().MatchInlineSnapshot("[String]!");
    }
}
