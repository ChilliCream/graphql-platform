using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Options;
using HotChocolate.Fusion.Results;
using HotChocolate.Serialization;
using HotChocolate.Types.Mutable;
using HotChocolate.Types.Mutable.Serialization;

namespace HotChocolate.Fusion.ApolloFederation;

public sealed class RequiresValidationTests
{
    private const string RequiresInvalid = "FEDERATION_REQUIRES_INVALID";

    [Fact]
    public void Compose_Should_ReportRequiresInvalid_When_RequiresSelectsUnknownLeaf()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(log, "\"nmae\"");

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' selects the field "
            + "'nmae', which does not exist on the type 'Product'.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_ReportRequiresInvalid_When_RequiresSelectsUnknownFieldBelowKnownField()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(log, "\"author { nmae }\"");

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' selects the field "
            + "'nmae', which does not exist on the type 'User'.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_ReportRequiresInvalid_When_RequiresSelectsTypenameBelowServedField()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(log, "\"publisher { __typename }\"");

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' selects "
            + "'__typename' on the type 'User', which is not supported.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_ReportRequiresInvalid_When_RequiresSelectsTypenameBelowExternalField()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(log, "\"author { __typename }\"");

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' selects "
            + "'__typename' on the type 'User', which is not supported.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_ReportRequiresInvalid_When_RequiresSelectsTypenameNextToKnownLeaf()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(log, "\"author { __typename name }\"");

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' selects "
            + "'__typename' on the type 'User', which is not supported.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_ReportRequiresInvalid_When_RequiresFieldsHaveSyntaxError()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(log, "\"author {\"");

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' has a 'fields' "
            + "argument that is not a valid selection.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_ReportRequiresInvalid_When_RequiresFieldsIsNotAString()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(log, "1");

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' has a 'fields' "
            + "argument that is not a valid selection.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_ReportRequiresInvalid_When_RequiresSelectsFragmentSpread()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(log, "\"author { ...AuthorFields }\"");

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' has a 'fields' "
            + "argument that is not a valid selection.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_ReportRequiresInvalid_When_RequiresSelectsObjectFieldWithoutSelectionSet()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(log, "\"author\"");

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' selects the field "
            + "'author' of the composite type 'User' without a selection set.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_ReportRequiresInvalid_When_RequiresSelectsLeafFieldWithSelectionSet()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(log, "\"author { name { length } }\"");

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' selects fields "
            + "on the type 'String', which is not an object or interface type.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_ReportRequiresInvalid_When_RequiresSelectsFieldsOnUnionType()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(log, "\"media { ... on Book { title } }\"");

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' selects fields "
            + "on the type 'Media', which is not an object or interface type.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_ReportRequiresInvalid_When_RequiresHasUnknownTypeCondition()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(log, "\"author { ... on Robot { name } }\"");

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' has the type "
            + "condition 'Robot', which is not an object or interface type.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_ReportRequiresInvalid_When_RequiresHasInlineFragmentWithoutTypeCondition()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(log, "\"author { ... { name } }\"");

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' contains an "
            + "inline fragment without a type condition, which is not supported.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_ReportRequiresInvalid_When_RequiresSelectsSameFieldNameAtDifferentPaths()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(log, "\"author { address { city } office { city } }\"");

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' selects the field "
            + "'city' more than once with different paths or selections, which is not supported.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_ReportRequiresInvalid_When_RequiresSelectsSameFieldWithDifferentSelections()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(log, "\"author { name } author { id }\"");

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' selects the field "
            + "'author' more than once with different paths or selections, which is not supported.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_ReportRequiresInvalid_When_RequiresSelectsSameFieldNameUnderTwoTypeConditions()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(
            log,
            "\"author { place { ... on WorkAddress { id } ... on HomeAddress { id } } }\"");

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' selects the field "
            + "'id' more than once with different paths or selections, which is not supported.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_ReportRequiresInvalid_When_RequiresHasUnionTypeCondition()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(
            log,
            "\"author { favoriteBook { ... on Media { ... on Book { title } } } }\"");

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' has the type "
            + "condition 'Media', which is not an object or interface type.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_ReportRequiresInvalid_When_RequiresNestsInlineFragmentInTopLevelFragment()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(log, "\"... on Product { ... on Product { id } }\"");

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' contains an "
            + "inline fragment directly inside the inline fragment on the type 'Product', which is not "
            + "supported.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_Succeed_When_RequiresRepeatsIdenticalSelection()
    {
        // arrange
        var log = new CompositionLog();

        // act
        var result = Compose(log, "\"author { name name }\"");

        // assert
        Assert.Empty(log);
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Apply_Should_AddNoRequireArgument_When_OneSelectionOfRequiresIsInvalid()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            type Product {
              id: ID!
              price: Int @external
              shippingEstimate: Int @requires(fields: "price nmae")
            }

            directive @external on FIELD_DEFINITION

            directive @requires(fields: String!) on FIELD_DEFINITION
            """);
        schema.Name = "A";
        var log = new CompositionLog();

        // act
        TransformRequiresToRequire.Apply(schema, log);

        // assert
        Assert.Equal(RequiresInvalid, Assert.Single(log).Code);
        SchemaFormatter.FormatAsString(schema).MatchInlineSnapshot(
            """
            type Product {
              id: ID!
              price: Int @external
              shippingEstimate: Int
            }

            directive @external on FIELD_DEFINITION

            directive @requires(fields: String!) on FIELD_DEFINITION
            """);
    }

    [Fact]
    public void Apply_Should_ReportRequiresInvalid_When_RequiresIsDeclaredOnInterfaceField()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            interface Product {
              id: ID!
              price: Int @external
              shippingEstimate: Int @requires(fields: "price")
            }

            directive @external on FIELD_DEFINITION

            directive @requires(fields: String!) on FIELD_DEFINITION
            """);
        schema.Name = "A";
        var log = new CompositionLog();

        // act
        TransformRequiresToRequire.Apply(schema, log);

        // assert
        var entry = Assert.Single(log);
        Assert.Equal(RequiresInvalid, entry.Code);
        Assert.Equal(
            "The '@requires' directive on 'Product.shippingEstimate' in schema 'A' is declared on a "
            + "field of the interface type 'Product', which is not supported.",
            entry.Message);
        SchemaFormatter.FormatAsString(schema).MatchInlineSnapshot(
            """
            interface Product {
              id: ID!
              price: Int @external
              shippingEstimate: Int
            }

            directive @external on FIELD_DEFINITION

            directive @requires(fields: String!) on FIELD_DEFINITION
            """);
    }

    private static CompositionResult<MutableSchemaDefinition> Compose(
        CompositionLog log,
        string fields)
    {
        var a =
            $$"""
            extend schema
              @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@external", "@requires", "@shareable"])

            type Product @key(fields: "id") {
              id: ID!
              author: User @external
              publisher: User
              media: Media @external
              shippingEstimate: Int @requires(fields: {{fields}})
            }

            type User @shareable {
              id: ID!
              name: String
              address: Address
              office: Address
              place: Place
              favoriteBook: Book
            }

            type Address @shareable {
              city: String
            }

            interface Place {
              id: ID!
            }

            type WorkAddress implements Place @shareable {
              id: ID!
            }

            type HomeAddress implements Place @shareable {
              id: ID!
            }

            union Media = Book

            type Book @shareable {
              title: String
            }

            type Query {
              product(id: ID!): Product
            }
            """;

        const string b =
            """
            extend schema
              @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@shareable"])

            type Product @key(fields: "id") {
              id: ID!
              author: User
              media: Media
            }

            type User @key(fields: "id") @shareable {
              id: ID!
              name: String
              address: Address
              office: Address
              place: Place
              favoriteBook: Book
            }

            type Address @shareable {
              city: String
            }

            interface Place {
              id: ID!
            }

            type WorkAddress implements Place @shareable {
              id: ID!
            }

            type HomeAddress implements Place @shareable {
              id: ID!
            }

            union Media = Book

            type Book @shareable {
              title: String
            }
            """;

        var composer = new SchemaComposer(
            [new SourceSchemaText("A", a), new SourceSchemaText("B", b)],
            new SchemaComposerOptions(),
            log);

        return composer.Compose();
    }
}
