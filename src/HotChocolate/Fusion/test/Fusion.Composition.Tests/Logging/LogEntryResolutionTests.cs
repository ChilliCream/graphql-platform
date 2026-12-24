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
        Assert.Equal(
            [
                (
                    "INVALID_FIELD_SHARING",
                    "Accounts",
                    "'User.name' is also defined in schema 'Reviews'. If both source schemas "
                    + "resolve the field the same way, add @shareable to it in schema 'Accounts'. "
                    + "If only schema 'Reviews' should resolve it, remove the field from schema "
                    + "'Accounts'. If schema 'Accounts' takes the field over, add "
                    + "'@override(from: \"Reviews\")' to it in schema 'Accounts'."),
                (
                    "INVALID_FIELD_SHARING",
                    "Reviews",
                    "'User.name' is also defined in schema 'Accounts'. If both source schemas "
                    + "resolve the field the same way, add @shareable to it in schema 'Reviews'. "
                    + "If only schema 'Accounts' should resolve it, remove the field from schema "
                    + "'Reviews'. If schema 'Reviews' takes the field over, add "
                    + "'@override(from: \"Accounts\")' to it in schema 'Reviews'.")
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
        var (_, log) = ComposeSourceSchemas(
            sourceSchemas,
            static o => o.Merger.AddFusionDefinitions = true);

        // assert
        var entry = Assert.Single(log);
        Assert.Equal("UNSATISFIABLE_QUERY_PATH", entry.Code);
        Assert.Equal(
            "Add a lookup for type 'Product' to schema 'Pricing', so that the gateway can enter "
            + "that schema to resolve 'Product.price'.",
            entry.Resolution);
    }

    [Fact]
    public void Compose_Should_NameConstantSchemaName_When_FusionDefinitionsAreNotAdded()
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
            "Add a lookup for type 'Product' to schema 'PRICING', so that the gateway can enter "
            + "that schema to resolve 'Product.price'.",
            entry.Resolution);
    }

    [Fact]
    public void Compose_Should_ProposeLookupInOneOfSchemas_When_SeveralSchemasLackALookup()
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
                "Offers",
                """
                type Query { offers: [Product] }

                type Product @key(fields: "id") { id: ID! price: Float @shareable }
                """),
            new(
                "Pricing",
                """
                type Query { products: [Product] }

                type Product @key(fields: "id") { id: ID! price: Float @shareable }
                """)
        ];

        // act
        var (_, log) = ComposeSourceSchemas(
            sourceSchemas,
            static o => o.Merger.AddFusionDefinitions = true);

        // assert
        var entry = Assert.Single(log);
        Assert.Equal("UNSATISFIABLE_QUERY_PATH", entry.Code);
        Assert.Equal(
            "Add a lookup for type 'Product' to one of the source schemas 'Offers', 'Pricing', so "
            + "that the gateway can enter that schema to resolve 'Product.price'.",
            entry.Resolution);
    }

    [Fact]
    public void Compose_Should_Succeed_When_ProposedLookupIsAdded()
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
                type Query {
                  products: [Product]
                  productById(id: ID!): Product @lookup @internal
                }

                type Product @key(fields: "id") { id: ID! price: Float }
                """)
        ];

        // act
        var (result, log) = ComposeSourceSchemas(sourceSchemas);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
    }

    [Fact]
    public void Compose_Should_KeepGenericFix_When_EveryCandidateSchemaHasALookup()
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
                type Query { productBySku(sku: String!): Product @lookup }

                type Product @key(fields: "sku") { sku: String! price: Float }
                """)
        ];

        // act
        var (_, log) = ComposeSourceSchemas(sourceSchemas);

        // assert
        var entry = Assert.Single(
            log,
            e => e.Message.StartsWith("Unable to access the field 'Product.price'", StringComparison.Ordinal));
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
