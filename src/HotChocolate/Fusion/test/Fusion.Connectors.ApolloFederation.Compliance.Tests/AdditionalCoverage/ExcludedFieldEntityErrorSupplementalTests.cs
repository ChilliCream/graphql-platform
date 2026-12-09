using HotChocolate.Execution;
using HotChocolate.Fusion.Conformance;

namespace HotChocolate.Fusion.AdditionalCoverage;

[Trait("Category", "Supplemental")]
public sealed class ExcludedFieldEntityErrorSupplementalTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])
        type Query { products: [Product] }
        type Product @key(fields: "id") { id: ID! }
        """;

    private const string PricingSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])
        type Product @key(fields: "id") { id: ID! price: Int currency: String! }
        """;

    [Fact]
    public async Task Execute_Should_ReportOnlyIncludedFields_When_EntitiesRequestFails()
    {
        // arrange
        const string reply = """{"data":null,"errors":[{"message":"pricing failed","path":["_entities"]}]}""";
        await using var gateway = await CreateGatewayAsync(reply);

        // act
        var result = await ExecuteAsync(gateway);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "pricing failed",
                  "path": [
                    "products",
                    0,
                    "price"
                  ]
                },
                {
                  "message": "pricing failed",
                  "path": [
                    "products",
                    1,
                    "price"
                  ]
                }
              ],
              "data": {
                "products": [
                  {
                    "id": "A",
                    "price": null
                  },
                  {
                    "id": "B",
                    "price": null
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_ReportOnlyIncludedFields_When_EntitiesEntryFails()
    {
        // arrange
        const string reply = """{"data":{"_entities":[{"price":10},null]},"errors":[{"message":"pricing failed","path":["_entities",1]}]}""";
        await using var gateway = await CreateGatewayAsync(reply);

        // act
        var result = await ExecuteAsync(gateway);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "pricing failed",
                  "path": [
                    "products",
                    1,
                    "price"
                  ]
                }
              ],
              "data": {
                "products": [
                  {
                    "id": "A",
                    "price": 10
                  },
                  {
                    "id": "B",
                    "price": null
                  }
                ]
              }
            }
            """);
    }

    private static async Task<FusionGateway> CreateGatewayAsync(string pricingReply)
    {
        const string catalogReply = """{"data":{"products":[{"id":"A"},{"id":"B"}]}}""";
        return await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog", CatalogSdl, _ => ScriptedReply.Json(catalogReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing", PricingSdl, _ => ScriptedReply.Json(pricingReply))));
    }

    private static async Task<IExecutionResult> ExecuteAsync(FusionGateway gateway)
        => await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query($show: Boolean!) { products { id price currency @include(if: $show) } }")
                .SetVariableValues(new Dictionary<string, object?> { ["show"] = false })
                .Build(),
            TestContext.Current.CancellationToken);
}
