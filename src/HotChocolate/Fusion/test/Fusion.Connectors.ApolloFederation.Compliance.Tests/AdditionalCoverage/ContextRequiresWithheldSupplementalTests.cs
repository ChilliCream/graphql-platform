using HotChocolate.Execution;
using HotChocolate.Fusion.Conformance;

namespace HotChocolate.Fusion.AdditionalCoverage;

[Trait("Category", "Supplemental")]
public sealed class ContextRequiresWithheldSupplementalTests
{
    [Fact]
    public async Task Execute_Should_ReportTheDependent_When_EntityReadingAContextMissesARequiredValue()
    {
        // arrange
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("metrics", () => ScriptedSubgraph.BuildAsync(
                "metrics",
                """
                extend schema @link(url: "https://specs.apollo.dev/federation/v2.8", import: ["@key"])
                type Product @key(fields: "id") { id: ID! weight: Int }
                """,
                _ => ScriptedReply.Json("""{"data":{"_entities":[{"weight":15},{"weight":20},{}]}}"""))),
            ("shipping", () => ScriptedSubgraph.BuildAsync(
                "shipping",
                """
                extend schema @link(url: "https://specs.apollo.dev/federation/v2.8", import: ["@key", "@external", "@requires", "@context", "@fromContext"])
                type Query { root: Root }
                type Root @context(name: "ctx") { currency: String products: [Product] }
                type Product @key(fields: "id") {
                  id: ID!
                  weight: Int @external
                  estimate(currency: String @fromContext(field: "$ctx { currency }")): Int @requires(fields: "weight")
                }
                """,
                request => ScriptedReply.Json(
                    request.Query?.Contains("_entities", StringComparison.Ordinal) == true
                        ? """{"data":{"_entities":[{"estimate":150},{"estimate":200}]}}"""
                        : """{"data":{"root":{"currency":"USD","products":[{"id":"A"},{"id":"B"},{"id":"C"}]}}}"""))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query Estimate { root { products { id estimate } } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "A value that this field requires is not available.",
                  "path": [
                    "root",
                    "products",
                    2,
                    "estimate"
                  ]
                }
              ],
              "data": {
                "root": {
                  "products": [
                    {
                      "id": "A",
                      "estimate": 150
                    },
                    {
                      "id": "B",
                      "estimate": 200
                    },
                    {
                      "id": "C",
                      "estimate": null
                    }
                  ]
                }
              }
            }
            """);
    }
}
