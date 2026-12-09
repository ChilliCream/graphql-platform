using System.Text;
using System.Text.Json;
using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.DiagnosedNull;

[Trait("Category", "Conformance")]
public sealed class DiagnosedNullTests
{
    private const string ProductsSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          products: [Product]
        }

        type Product @key(fields: "upc") {
          upc: ID!
          name: String
        }
        """;

    private const string MetricsSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Product @key(fields: "upc") {
          upc: ID!
          weight: Int
        }
        """;

    private const string ShippingSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@external", "@requires"])

        type Product @key(fields: "upc") {
          upc: ID!
          weight: Int @external
          shippingEstimate: Int @requires(fields: "weight")
        }
        """;

    private const string ProductsReply =
        """
        {"data":{"products":[{"name":"Table","upc":"1"},{"name":"Chair","upc":"2"},{"name":"Lamp","upc":"3"}]}}
        """;

    private const string MetricsReply =
        """
        {"errors":[{"message":"weight unavailable for product 2","path":["_entities",1,"weight"],"extensions":{"code":"WEIGHT_UNAVAILABLE"}}],"data":{"_entities":[{"weight":15},{"weight":null},{"weight":42}]}}
        """;

    [Fact]
    public async Task WeightAndEstimate_Should_ComputeEstimateFromNull_When_RequiredWeightIsNullWithError()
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
                request => ScriptedReply.Json(AnswerShippingEstimates(request)))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query WeightAndEstimate { products { name weight shippingEstimate } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "weight unavailable for product 2",
                  "path": [
                    "products",
                    1,
                    "weight"
                  ],
                  "extensions": {
                    "code": "WEIGHT_UNAVAILABLE"
                  }
                }
              ],
              "data": {
                "products": [
                  {
                    "name": "Table",
                    "weight": 15,
                    "shippingEstimate": 150
                  },
                  {
                    "name": "Chair",
                    "weight": null,
                    "shippingEstimate": 99
                  },
                  {
                    "name": "Lamp",
                    "weight": 42,
                    "shippingEstimate": 420
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task EstimateOnly_Should_ReportNoError_When_ErroredRequirementIsNotSelected()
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
                request => ScriptedReply.Json(AnswerShippingEstimates(request)))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query EstimateOnly { products { name shippingEstimate } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "products": [
                  {
                    "name": "Table",
                    "shippingEstimate": 150
                  },
                  {
                    "name": "Chair",
                    "shippingEstimate": 99
                  },
                  {
                    "name": "Lamp",
                    "shippingEstimate": 420
                  }
                ]
              }
            }
            """);
    }

    // A null weight ships at the flat rate of 99, any other weight at 10 per unit.
    private static string AnswerShippingEstimates(ScriptedRequest request)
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
                writer.WriteNumber(
                    "shippingEstimate",
                    representation.GetProperty("weight") is { ValueKind: JsonValueKind.Number } weight
                        ? weight.GetInt32() * 10
                        : 99);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
