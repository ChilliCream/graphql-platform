using HotChocolate.Fusion.Logging;
using HotChocolate.Types.Mutable.Serialization;

namespace HotChocolate.Fusion.ApolloFederation;

public sealed class FederationSchemaAnalyzerTests
{
    [Fact]
    public void Validate_Should_ProposeFederationV2Link_When_FederationVersionIsMissing()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            type Query {
              product: Product
            }

            type Product {
              id: ID!
            }
            """);
        schema.Name = "products";
        var log = new CompositionLog();

        // act
        FederationSchemaAnalyzer.Validate(schema, log);

        // assert
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.FederationV1NotSupported, entry.Code);
        Assert.Equal(
            "Link schema 'products' to the Apollo Federation v2 specification with @link, or set "
            + "'extensions.chillicream.apolloFederationSupport.version' to \"1.0\" in its source "
            + "schema settings.",
            entry.Resolution);
    }

    [Fact]
    public void Validate_Should_ProposeRemovingDirective_When_ComposeDirectiveIsDefined()
    {
        // arrange
        var schema = SchemaParser.Parse(
            """
            schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@composeDirective"]) {
              query: Query
            }

            directive @link(url: String! import: [String!]) repeatable on SCHEMA
            directive @composeDirective(name: String!) repeatable on SCHEMA

            type Query {
              product: String
            }
            """);
        schema.Name = "products";
        var log = new CompositionLog();

        // act
        FederationSchemaAnalyzer.Validate(schema, log);

        // assert
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.FederationDirectiveNotSupported, entry.Code);
        Assert.Equal(
            "Remove @composeDirective and its definition from schema 'products'.",
            entry.Resolution);
    }
}
