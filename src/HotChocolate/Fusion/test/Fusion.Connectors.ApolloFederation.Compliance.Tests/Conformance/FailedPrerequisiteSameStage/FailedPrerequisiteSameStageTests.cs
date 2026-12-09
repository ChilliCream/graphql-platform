using System.Text;
using System.Text.Json;
using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.FailedPrerequisiteSameStage;

[Trait("Category", "Conformance")]
public sealed class FailedPrerequisiteSameStageTests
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
          weight: Int
        }
        """;

    private const string PricingSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@external", "@requires"])

        type Product @key(fields: "id") {
          id: ID!
          weight: Int @external
          price: Int
          estimate: Int @requires(fields: "weight")
        }
        """;

    private const string ProductsReply =
        """
        {"data":{"products":[{"id":"A","name":"Amber","weight":10},{"id":"B","name":"Blue"},{"id":"C","name":"Coral","weight":30}]}}
        """;

    [Fact]
    public async Task PriceAndEstimate_Should_ReportErrorAtEachDependentField_When_RequiredWeightIsMissing()
    {
        // arrange
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("products", () => ScriptedSubgraph.BuildAsync(
                "products",
                ProductsSdl,
                _ => ScriptedReply.Json(ProductsReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                request => ScriptedReply.Json(AnswerPricing(request)))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query PriceAndEstimate { products { id name price estimate } }")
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
                    "price"
                  ]
                }
              ],
              "data": {
                "products": [
                  {
                    "id": "A",
                    "name": "Amber",
                    "price": 15,
                    "estimate": 20
                  },
                  {
                    "id": "B",
                    "name": "Blue",
                    "price": null,
                    "estimate": null
                  },
                  {
                    "id": "C",
                    "name": "Coral",
                    "price": 35,
                    "estimate": 60
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task EstimateOnly_Should_ReportErrorAtDependentField_When_RequiredWeightIsMissing()
    {
        // arrange
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("products", () => ScriptedSubgraph.BuildAsync(
                "products",
                ProductsSdl,
                _ => ScriptedReply.Json(ProductsReply))),
            ("pricing", () => ScriptedSubgraph.BuildAsync(
                "pricing",
                PricingSdl,
                request => ScriptedReply.Json(AnswerPricing(request)))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query EstimateOnly { products { id name estimate } }")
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
                    "id": "A",
                    "name": "Amber",
                    "estimate": 20
                  },
                  {
                    "id": "B",
                    "name": "Blue",
                    "estimate": null
                  },
                  {
                    "id": "C",
                    "name": "Coral",
                    "estimate": 60
                  }
                ]
              }
            }
            """);
    }

    // Answers an estimate of twice the weight of each representation and, when the request
    // selects it, a price of the weight plus five.
    private static string AnswerPricing(ScriptedRequest request)
    {
        var selectsPrice = request.Query!.Contains("price", StringComparison.Ordinal);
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

                if (selectsPrice)
                {
                    writer.WriteNumber("price", weight + 5);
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
