using static HotChocolate.Fusion.CompositionTestHelper;

namespace HotChocolate.Fusion.Logging;

public sealed class LogEntryResolutionTests
{
    [Fact]
    public void Compose_Should_ProposeShareable_When_FieldIsDefinedInTwoSchemas()
    {
        // arrange
        SourceSchemaText[] sourceSchemas =
        [
            new(
                "Accounts",
                """
                type Query { userById(id: ID!): User @lookup }

                type User @key(fields: "id") { id: ID! name: String }
                """),
            new(
                "Reviews",
                """
                type Query { reviewerById(id: ID!): User @lookup }

                type User @key(fields: "id") { id: ID! name: String }
                """)
        ];

        // act
        var (_, log) = ComposeSourceSchemas(sourceSchemas);

        // assert
        const string resolution =
            "Add @shareable to 'User.name', or to its type, in every source schema that defines "
            + "the field. If only one source schema should resolve the field, remove it from the "
            + "other source schemas.";
        Assert.Equal(
            [
                ("INVALID_FIELD_SHARING", "Accounts", resolution),
                ("INVALID_FIELD_SHARING", "Reviews", resolution)
            ],
            log.Select(e => (e.Code, e.Schema!.Name, e.Resolution!)));
    }

    [Fact]
    public void Compose_Should_NameBothTypes_When_OutputFieldTypesAreNotMergeable()
    {
        // arrange
        SourceSchemaText[] sourceSchemas =
        [
            new(
                "Catalog",
                """
                type Query { productById(id: ID!): Product @lookup }

                type Product @key(fields: "id") { id: ID! price: Int @shareable }
                """),
            new(
                "Pricing",
                """
                type Query { pricedProductById(id: ID!): Product @lookup }

                type Product @key(fields: "id") { id: ID! price: Float @shareable }
                """)
        ];

        // act
        var (_, log) = ComposeSourceSchemas(sourceSchemas);

        // assert
        var entry = Assert.Single(log);
        Assert.Equal("OUTPUT_FIELD_TYPES_NOT_MERGEABLE", entry.Code);
        Assert.Equal(
            "Change the type of 'Product.price' in schema 'Catalog' ('Int') or in schema 'Pricing' "
            + "('Float') so that both source schemas declare the same type.",
            entry.Resolution);
    }

    [Fact]
    public void Compose_Should_ProposeLookup_When_FieldIsNotReachable()
    {
        // arrange
        SourceSchemaText[] sourceSchemas =
        [
            new(
                "Catalog",
                """
                type Query { productById(id: ID!): Product @lookup }

                type Product @key(fields: "id") { id: ID! name: String }
                """),
            new(
                "Pricing",
                """
                type Query { products: [Product] }

                type Product @key(fields: "id") { id: ID! price: Float }
                """)
        ];

        // act
        var (_, log) = ComposeSourceSchemas(sourceSchemas);

        // assert
        var entry = Assert.Single(log);
        Assert.Equal("UNSATISFIABLE_QUERY_PATH", entry.Code);
        Assert.Equal(
            "Add a lookup for the type that declares 'Product.price' to the source schema that "
            + "defines the field, or align the keys of that type across the source schemas. The "
            + "nested entries name the step that failed.",
            entry.Resolution);
    }

    [Fact]
    public void Compose_Should_ProposeNullableReturnType_When_LookupReturnsNonNullableType()
    {
        // arrange
        SourceSchemaText[] sourceSchemas =
        [
            new(
                "Catalog",
                """
                type Query { productById(id: ID!): Product! @lookup }

                type Product @key(fields: "id") { id: ID! name: String }
                """)
        ];

        // act
        var (result, log) = ComposeSourceSchemas(sourceSchemas);

        // assert
        Assert.True(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(LogSeverity.Warning, entry.Severity);
        Assert.Equal(
            "Change the return type of 'Query.productById' in schema 'Catalog' to a nullable type.",
            entry.Resolution);
    }
}
