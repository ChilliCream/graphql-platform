using System.Collections.Immutable;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Options;
using HotChocolate.Fusion.Results;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.ApolloFederation;

public sealed class RequiresPathCompositionTests
{
    private const string Header =
        """
        extend schema
          @link(
            url: "https://specs.apollo.dev/federation/v2.3",
            import: ["@key", "@external", "@requires", "@shareable"])

        """;

    [Fact]
    public void Compose_Should_Succeed_When_RequiresSelectsExternalLeaf()
    {
        // arrange
        const string a =
            Header
            + """
              type Query {
                products: [Product]
              }

              type Product @key(fields: "id") {
                id: ID!
                price: Float @external
                shippingCost: Float @requires(fields: "price")
              }
              """;

        const string b =
            Header
            + """
              type Product @key(fields: "id") {
                id: ID!
                price: Float
              }
              """;

        // act
        var (result, log) = Compose(a, b);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
    }

    [Fact]
    public void Compose_Should_Succeed_When_RequiresPassesThroughLocalFieldToExternalLeaf()
    {
        // arrange
        const string a =
            Header
            + """
              type Query {
                products: [Product]
              }

              type Product @key(fields: "id") {
                id: ID!
                author: Author
                headline: String @requires(fields: "author { yearsOfExperience }")
              }

              type Author @key(fields: "id") {
                id: ID!
                yearsOfExperience: Int @external
              }
              """;

        const string b =
            Header
            + """
              type Author @key(fields: "id") {
                id: ID!
                yearsOfExperience: Int
              }
              """;

        // act
        var (result, log) = Compose(a, b);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
    }

    [Fact]
    public void Compose_Should_Succeed_When_RequiresReadsLocalLeafBelowExternalField()
    {
        // arrange
        const string a =
            Header
            + """
              type Query {
                products: [Product]
              }

              type Product @key(fields: "id") {
                id: ID!
                category: Category @external
                label: String @requires(fields: "category { name }")
              }

              type Category {
                name: String @shareable
              }
              """;

        const string b =
            Header
            + """
              type Product @key(fields: "id") {
                id: ID!
                category: Category
              }

              type Category {
                name: String @shareable
              }
              """;

        // act
        var (result, log) = Compose(a, b);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
    }

    [Fact]
    public void Compose_Should_Succeed_When_RequiresPassesThroughLocalFieldWithArgument()
    {
        // arrange
        const string a =
            Header
            + """
              type Query {
                posts: [Post]
              }

              type Post @key(fields: "id") {
                id: ID!
                comments(limit: Int!): [Comment]
                author: Author @requires(fields: "comments(limit: 3) { authorId }")
              }

              type Comment @key(fields: "id") {
                id: ID!
                authorId: ID @external
              }

              type Author {
                id: ID!
                name: String
              }
              """;

        const string b =
            Header
            + """
              type Comment @key(fields: "id") {
                id: ID!
                authorId: ID
              }
              """;

        // act
        var (result, log) = Compose(a, b);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
    }

    [Fact]
    public void Compose_Should_Succeed_When_ImplementingTypeDeclaresInterfaceFieldOnPathExternal()
    {
        // arrange
        const string a =
            Header
            + """
              type Query {
                items: [Item]
              }

              type Item @key(fields: "id") {
                id: ID!
                media: Media
                ownerLabel: String @requires(fields: "media { owner { name } }")
              }

              interface Media {
                id: ID!
                owner: Owner
              }

              type Photo implements Media @key(fields: "id") {
                id: ID!
                owner: Owner @external
              }

              type Video implements Media {
                id: ID!
                owner: Owner
              }

              type Owner @key(fields: "id") {
                id: ID!
                name: String @shareable
              }
              """;

        const string b =
            Header
            + """
              type Photo @key(fields: "id") {
                id: ID!
                owner: Owner
              }

              type Owner @key(fields: "id") {
                id: ID!
                name: String @shareable
              }
              """;

        // act
        var (result, log) = Compose(a, b);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
    }

    [Fact]
    public void Compose_Should_Succeed_When_RequiresReadsFieldOfExternalType()
    {
        // arrange
        const string a =
            Header
            + """
              type Query {
                products: [Product]
              }

              type Product @key(fields: "id") {
                id: ID!
                category: Category @external
                hint: String @requires(fields: "category { averagePrice(currency: \"USD\") }")
              }

              type Category @external {
                averagePrice(currency: String!): Float
              }
              """;

        const string b =
            Header
            + """
              type Product @key(fields: "id") {
                id: ID!
                category: Category
              }

              type Category {
                averagePrice(currency: String!): Float
              }
              """;

        // act
        var (result, log) = Compose(a, b);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
    }

    [Fact]
    public void Compose_Should_Fail_When_RequiresSelectsLocalLeaf()
    {
        // arrange
        const string a =
            Header
            + """
              type Query {
                products: [Product]
              }

              type Product @key(fields: "id") {
                id: ID!
                weight: Float @shareable
                shippingCost: Float @requires(fields: "weight")
              }
              """;

        const string b =
            Header
            + """
              type Product @key(fields: "id") {
                id: ID!
                weight: Float @shareable
              }
              """;

        // act
        var (result, log) = Compose(a, b);

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(
            [
                "REQUIRE_INVALID_FIELDS: The @require directive on argument "
                + "'Product.shippingCost(weight:)' in schema 'A' specifies an invalid field "
                + "selection against the composed schema."
            ],
            FormatLog(log));
        Assert.Equal(
            [
                "The required path 'Product.weight' selects only fields that "
                + "the requiring source schema 'A' serves."
            ],
            GetRequireErrors(log));
    }

    [Fact]
    public void Compose_Should_Fail_When_RequiresSelectsLocalLeafBelowLocalField()
    {
        // arrange
        const string a =
            Header
            + """
              type Query {
                products: [Product]
              }

              type Product @key(fields: "id") {
                id: ID!
                author: Author
                headline: String @requires(fields: "author { id }")
              }

              type Author @key(fields: "id") {
                id: ID!
              }
              """;

        const string b =
            Header
            + """
              type Author @key(fields: "id") {
                id: ID!
                yearsOfExperience: Int
              }
              """;

        // act
        var (result, log) = Compose(a, b);

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(
            [
                "REQUIRE_INVALID_FIELDS: The @require directive on argument "
                + "'Product.headline(author:)' in schema 'A' specifies an invalid field "
                + "selection against the composed schema."
            ],
            FormatLog(log));
        Assert.Equal(
            [
                "The required path 'Product.author.id' selects only fields that "
                + "the requiring source schema 'A' serves."
            ],
            GetRequireErrors(log));
    }

    [Fact]
    public void Compose_Should_Fail_When_RequiresSelectsLocalLeafNextToExternalLeaf()
    {
        // arrange
        const string a =
            Header
            + """
              type Query {
                products: [Product]
              }

              type Product @key(fields: "id") {
                id: ID!
                author: Author
                headline: String @requires(fields: "author { id yearsOfExperience }")
              }

              type Author @key(fields: "id") {
                id: ID!
                yearsOfExperience: Int @external
              }
              """;

        const string b =
            Header
            + """
              type Author @key(fields: "id") {
                id: ID!
                yearsOfExperience: Int
              }
              """;

        // act
        var (result, log) = Compose(a, b);

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(
            [
                "REQUIRE_INVALID_FIELDS: The @require directive on argument "
                + "'Product.headline(author:)' in schema 'A' specifies an invalid field "
                + "selection against the composed schema."
            ],
            FormatLog(log));
        Assert.Equal(
            [
                "The required path 'Product.author.id' selects only fields that "
                + "the requiring source schema 'A' serves."
            ],
            GetRequireErrors(log));
    }

    [Fact]
    public void Compose_Should_DropRequirement_When_RequiresSelectsTypenameBelowLocalField()
    {
        // arrange
        const string a =
            Header
            + """
              type Query {
                products: [Product]
              }

              type Product @key(fields: "id") {
                id: ID!
                author: Author
                headline: String @requires(fields: "author { __typename }")
              }

              type Author @key(fields: "id") {
                id: ID!
              }
              """;

        const string b =
            Header
            + """
              type Author @key(fields: "id") {
                id: ID!
                yearsOfExperience: Int
              }
              """;

        // act
        var (result, log) = Compose(a, b);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
        Assert.False(HasRequirement(result, "Product", "headline"));
    }

    [Fact]
    public void Compose_Should_DropRequirement_When_RequiresSelectsTypenameBelowExternalField()
    {
        // arrange
        const string a =
            Header
            + """
              type Query {
                products: [Product]
              }

              type Product @key(fields: "id") {
                id: ID!
                category: Category @external
                label: String @requires(fields: "category { __typename }")
              }

              type Category {
                name: String @shareable
              }
              """;

        const string b =
            Header
            + """
              type Product @key(fields: "id") {
                id: ID!
                category: Category
              }

              type Category {
                name: String @shareable
              }
              """;

        // act
        var (result, log) = Compose(a, b);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
        Assert.False(HasRequirement(result, "Product", "label"));
    }

    private static bool HasRequirement(
        CompositionResult<MutableSchemaDefinition> result,
        string typeName,
        string fieldName)
        => result.Value.Types.GetType<MutableObjectTypeDefinition>(typeName)
            .Fields[fieldName]
            .Directives
            .ContainsName("fusion__requires");

    private static string[] FormatLog(CompositionLog log)
        => [.. log.Select(e => $"{e.Code}: {e.Message}")];

    private static ImmutableArray<string> GetRequireErrors(CompositionLog log)
        => (ImmutableArray<string>)log.Single(e => e.Code == LogEntryCodes.RequireInvalidFields)
            .Extensions["errors"]!;

    private static (CompositionResult<MutableSchemaDefinition> Result, CompositionLog Log) Compose(
        string a,
        string b)
    {
        var log = new CompositionLog();
        var composer = new SchemaComposer(
            [new SourceSchemaText("A", a), new SourceSchemaText("B", b)],
            new SchemaComposerOptions
            {
                Satisfiability = new SatisfiabilityOptions { IncludeSatisfiabilityPaths = true }
            },
            log);

        return (composer.Compose(), log);
    }
}
