using System.Text;
using System.Text.Json;
using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.HiddenRowConsumer;

[Trait("Category", "Conformance")]
public sealed class HiddenRowConsumerTests
{
    internal const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@inaccessible"])

        interface Item {
          id: ID!
          common: String
        }

        type Visible implements Item @key(fields: "id") {
          id: ID!
          common: String
          neighbors: [Item]
        }

        type Private implements Item @inaccessible {
          id: ID!
          common: String
        }

        type Query {
          shown: Visible
        }
        """;

    internal const string StatsSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@external", "@requires"])

        interface Item {
          id: ID!
          common: String
        }

        type Visible @key(fields: "id") {
          id: ID!
          neighbors: [Item] @external
          neighborCount: Int @requires(fields: "neighbors { common }")
        }
        """;

    private const string CatalogReply =
        """
        {"errors":[{"message":"common is unavailable for p1","path":["shown","neighbors",0,"common"],"extensions":{"code":"COMMON_UNAVAILABLE"}}],"data":{"shown":{"id":"v1","neighbors":[{"__typename":"Private","id":"p1","common":null},{"__typename":"Visible","id":"v2","common":"common-v2"}]}}}
        """;

    [Fact]
    public async Task PrivateConsumerFailure_Should_CountNeighborsWithCommon_When_NeighborCommonIsNullWithError()
    {
        // arrange
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(CatalogReply))),
            ("stats", () => ScriptedSubgraph.BuildAsync(
                "stats",
                StatsSdl,
                request => ScriptedReply.Json(AnswerNeighborCounts(request)))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query PrivateConsumerFailure { shown { id neighborCount neighbors { id common } } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "common is unavailable for p1",
                  "path": [
                    "shown",
                    "neighbors",
                    0,
                    "common"
                  ],
                  "extensions": {
                    "code": "COMMON_UNAVAILABLE"
                  }
                }
              ],
              "data": {
                "shown": {
                  "id": "v1",
                  "neighborCount": 1,
                  "neighbors": [
                    null,
                    {
                      "id": "v2",
                      "common": "common-v2"
                    }
                  ]
                }
              }
            }
            """);
    }

    // Counts the neighbors of each representation whose carried common is a string.
    private static string AnswerNeighborCounts(ScriptedRequest request)
    {
        using var stream = new MemoryStream();

        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("data");
            writer.WriteStartArray("_entities");

            foreach (var representation in request.Variables!.Value.GetProperty("representations").EnumerateArray())
            {
                var count = 0;

                foreach (var neighbor in representation.GetProperty("neighbors").EnumerateArray())
                {
                    if (neighbor.GetProperty("common").ValueKind is JsonValueKind.String)
                    {
                        count++;
                    }
                }

                writer.WriteStartObject();
                writer.WriteNumber("neighborCount", count);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
