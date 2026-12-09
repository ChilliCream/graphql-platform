using System.Text;
using System.Text.Json;
using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.RequiresErasure;

[Trait("Category", "Conformance")]
public sealed class RequiresErasureTests
{
    internal const string ProductsSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          products: [Product]
        }

        type Product @key(fields: "sku") {
          sku: ID!
          name: String
        }
        """;

    internal const string MetricsSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Product @key(fields: "sku") {
          sku: ID!
          weight: Int!
        }
        """;

    internal const string ShippingSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@external", "@requires"])

        type Product @key(fields: "sku") {
          sku: ID!
          weight: Int! @external
          estimate: Int @requires(fields: "weight")
        }
        """;

    internal const string ProductsReply =
        """
        {"data":{"products":[{"sku":"A","name":"Amber"},{"sku":"B","name":"Blue"},{"sku":"C","name":"Coral"}]}}
        """;

    private const string MetricsReply =
        """
        {"errors":[{"message":"weight unavailable for product B","locations":[{"line":1,"column":101}],"path":["_entities",1,"weight"],"extensions":{"code":"WEIGHT_UNAVAILABLE"}}],"data":{"_entities":[{"weight":10},null,{"weight":30}]}}
        """;

    [Fact]
    public async Task EstimateOnly_Should_ReportErrorAtDependentField_When_SourceNullsTheEntityOfTheRequiredWeight()
    {
        // arrange
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("products", () => ScriptedSubgraph.BuildAsync(
                "products",
                ProductsSdl,
                _ => ScriptedReply.Json(ProductsReply))),
            ("metrics", () => ScriptedSubgraph.BuildAsync(
                "metrics",
                MetricsSdl,
                _ => ScriptedReply.Json(MetricsReply))),
            ("shipping", () => ScriptedSubgraph.BuildAsync(
                "shipping",
                ShippingSdl,
                request => ScriptedReply.Json(AnswerEstimates(request)))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query EstimateOnly { products { sku name estimate } }")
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
                    "products",
                    1,
                    "estimate"
                  ]
                }
              ],
              "data": {
                "products": [
                  {
                    "sku": "A",
                    "name": "Amber",
                    "estimate": 20
                  },
                  {
                    "sku": "B",
                    "name": "Blue",
                    "estimate": null
                  },
                  {
                    "sku": "C",
                    "name": "Coral",
                    "estimate": 60
                  }
                ]
              }
            }
            """);
    }

    // Answers an estimate of twice the weight of each representation.
    internal static string AnswerEstimates(ScriptedRequest request)
    {
        using var stream = new MemoryStream();

        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("data");
            writer.WriteStartArray("_entities");

            foreach (var representation in request.Variables!.Value.GetProperty("representations").EnumerateArray())
            {
                writer.WriteStartObject();
                writer.WriteNumber("estimate", representation.GetProperty("weight").GetInt32() * 2);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
