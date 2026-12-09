using System.Text;
using System.Text.Json;
using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.HiddenAbsence;

[Trait("Category", "Conformance")]
public sealed class HiddenAbsenceTests
{
    private const string ProductsSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          products: [Product]
        }

        type Product @key(fields: "id") {
          id: ID!
          name: String
        }
        """;

    private const string NullableKeyProductsSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          products: [Product]
        }

        type Product @key(fields: "id") {
          id: ID
          name: String
        }
        """;

    private const string MetricsSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Product @key(fields: "id") {
          id: ID!
          weight: Int
        }
        """;

    private const string ShippingSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@external", "@requires"])

        type Product @key(fields: "id") {
          id: ID!
          weight: Int @external
          estimate: Int @requires(fields: "weight")
        }
        """;

    private const string ProductsReply =
        """
        {"data":{"products":[{"id":"A","name":"Amber"},{"id":"B","name":"Blue"},{"id":"C","name":"Coral"}]}}
        """;

    private const string MetricsReply =
        """
        {"data":{"_entities":[{"weight":15},{"weight":null},{}]}}
        """;

    [Fact]
    public async Task Estimate_Should_ReportErrorAtDependentField_When_RequiredWeightIsMissing()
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
                .SetDocument("query Estimate { products { id name estimate } }")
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
                    2,
                    "estimate"
                  ]
                }
              ],
              "data": {
                "products": [
                  {
                    "id": "A",
                    "name": "Amber",
                    "estimate": 150
                  },
                  {
                    "id": "B",
                    "name": "Blue",
                    "estimate": 99
                  },
                  {
                    "id": "C",
                    "name": "Coral",
                    "estimate": null
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task Estimate_Should_ReportErrorOnlyForMissingWeight_When_AnotherProductHasNullKey()
    {
        // arrange
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("products", () => ScriptedSubgraph.BuildAsync(
                "products",
                NullableKeyProductsSdl,
                _ => ScriptedReply.Json(
                    """
                    {"data":{"products":[{"id":"A","name":"Amber"},{"id":null,"name":"Blue"},{"id":"C","name":"Coral"}]}}
                    """))),
            ("metrics", () => ScriptedSubgraph.BuildAsync(
                "metrics",
                MetricsSdl,
                _ => ScriptedReply.Json(
                    """
                    {"data":{"_entities":[{"weight":15},{}]}}
                    """))),
            ("shipping", () => ScriptedSubgraph.BuildAsync(
                "shipping",
                ShippingSdl,
                request => ScriptedReply.Json(AnswerEstimates(request)))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query Estimate { products { id name estimate } }")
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
                    2,
                    "estimate"
                  ]
                }
              ],
              "data": {
                "products": [
                  {
                    "id": "A",
                    "name": "Amber",
                    "estimate": 150
                  },
                  {
                    "id": null,
                    "name": "Blue",
                    "estimate": null
                  },
                  {
                    "id": "C",
                    "name": "Coral",
                    "estimate": null
                  }
                ]
              }
            }
            """);
    }

    // Answers an estimate of ten times the weight of each representation, or 99 for a null weight.
    private static string AnswerEstimates(ScriptedRequest request)
    {
        using var stream = new MemoryStream();

        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("data");
            writer.WriteStartArray("_entities");

            foreach (var representation in request.Variables!.Value.GetProperty("representations").EnumerateArray())
            {
                var weight = representation.GetProperty("weight");

                writer.WriteStartObject();
                writer.WriteNumber("estimate", weight.ValueKind is JsonValueKind.Null ? 99 : weight.GetInt32() * 10);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
