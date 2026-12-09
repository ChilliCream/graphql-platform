using System.Text;
using System.Text.Json;
using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.HiddenCauseMultiplicity;

[Trait("Category", "Conformance")]
public sealed class HiddenCauseMultiplicityTests
{
    private const string ProductsSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          products: [Product]
          repeated: [Product]
        }

        type Product @key(fields: "id") {
          id: ID!
        }
        """;

    private const string MetricsSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Product @key(fields: "id") {
          id: ID!
          weight: Int!
        }
        """;

    private const string ShippingSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@external", "@requires"])

        type Product @key(fields: "id") {
          id: ID!
          weight: Int! @external
          estimate(insured: Boolean): Int @requires(fields: "weight")
        }
        """;

    private const string ProductsReply =
        """
        {"data":{"products":[{"id":"A"},{"id":"B"},{"id":"C"}]}}
        """;

    private const string RepeatedReply =
        """
        {"data":{"repeated":[{"id":"A"},{"id":"B"},{"id":"C"},{"id":"B"}]}}
        """;

    private const string MetricsReply =
        """
        {"errors":[{"message":"weight unavailable for product B","locations":[{"line":1,"column":101}],"path":["_entities",1,"weight"],"extensions":{"code":"WEIGHT_UNAVAILABLE"}}],"data":{"_entities":[{"weight":10},null,{"weight":30}]}}
        """;

    [Fact]
    public async Task Aliases_Should_ReportErrorAtEachAlias_When_SourceNullsTheEntityOfTheRequiredWeight()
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
                .SetDocument("query Aliases { products { id estimate insured: estimate(insured: true) } }")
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
                },
                {
                  "message": "A value that this field requires is not available.",
                  "path": [
                    "products",
                    1,
                    "insured"
                  ]
                }
              ],
              "data": {
                "products": [
                  {
                    "id": "A",
                    "estimate": 20,
                    "insured": 25
                  },
                  {
                    "id": "B",
                    "estimate": null,
                    "insured": null
                  },
                  {
                    "id": "C",
                    "estimate": 60,
                    "insured": 65
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task Ordinals_Should_ReportErrorAtEachOrdinal_When_SourceNullsTheEntityOfTheRequiredWeight()
    {
        // arrange
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("products", () => ScriptedSubgraph.BuildAsync(
                "products",
                ProductsSdl,
                _ => ScriptedReply.Json(RepeatedReply))),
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
                .SetDocument("query Ordinals { repeated { id estimate } }")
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
                    "repeated",
                    1,
                    "estimate"
                  ]
                },
                {
                  "message": "A value that this field requires is not available.",
                  "path": [
                    "repeated",
                    3,
                    "estimate"
                  ]
                }
              ],
              "data": {
                "repeated": [
                  {
                    "id": "A",
                    "estimate": 20
                  },
                  {
                    "id": "B",
                    "estimate": null
                  },
                  {
                    "id": "C",
                    "estimate": 60
                  },
                  {
                    "id": "B",
                    "estimate": null
                  }
                ]
              }
            }
            """);
    }

    // Answers an estimate of twice the weight of each representation and, when the request
    // selects it, the insured estimate five above it.
    private static string AnswerEstimates(ScriptedRequest request)
    {
        var selectsInsured = request.Query!.Contains("insured", StringComparison.Ordinal);
        using var stream = new MemoryStream();

        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("data");
            writer.WriteStartArray("_entities");

            foreach (var representation in request.Variables!.Value.GetProperty("representations").EnumerateArray())
            {
                var weight = representation.GetProperty("weight").GetInt32();

                writer.WriteStartObject();

                if (selectsInsured)
                {
                    writer.WriteNumber("insured", (weight * 2) + 5);
                }

                writer.WriteNumber("estimate", weight * 2);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
