using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.HiddenRowHop;

[Trait("Category", "Conformance")]
public sealed class HiddenRowHopTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@inaccessible"])

        interface Item @key(fields: "id") {
          id: ID!
          common: String
        }

        type Visible implements Item @key(fields: "id") {
          id: ID!
          common: String
        }

        type Private implements Item @key(fields: "id") @inaccessible {
          id: ID!
          common: String
        }

        type Query {
          items: [Item]
          alive: String
        }
        """;

    private const string ExtraSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@interfaceObject"])

        type Item @key(fields: "id") @interfaceObject {
          id: ID!
          extra: String
        }
        """;

    private const string NotesSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key", "@interfaceObject"])

        type Item @key(fields: "id") @interfaceObject {
          id: ID!
          note: String
        }
        """;

    [Fact]
    public async Task RequestFailure_Should_ReportErrorAtEachRowField_When_InterfaceObjectEntitiesRequestFails()
    {
        // arrange
        const string catalogReply =
            """
            {"data":{"items":[{"__typename":"Visible","id":"v1"},{"__typename":"Private","id":"p1"},{"__typename":"Visible","id":"v2"}],"alive":"yes"}}
            """;

        const string extraReply =
            """
            {"errors":[{"message":"extra holds no item p1","locations":[{"line":1,"column":37}],"path":["_entities"],"extensions":{"code":"UNKNOWN_ITEM"}}],"data":null}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(catalogReply))),
            ("extra", () => ScriptedSubgraph.BuildAsync(
                "extra",
                ExtraSdl,
                _ => ScriptedReply.Json(extraReply))),
            ("notes", () => ScriptedSubgraph.BuildAsync(
                "notes",
                NotesSdl,
                _ => ScriptedReply.Json("""{"data":null}"""))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query RequestFailure {
                      items {
                        id
                        extra
                      }
                      alive
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "extra holds no item p1",
                  "path": [
                    "items",
                    0,
                    "extra"
                  ],
                  "extensions": {
                    "code": "UNKNOWN_ITEM"
                  }
                },
                {
                  "message": "extra holds no item p1",
                  "path": [
                    "items",
                    1,
                    "extra"
                  ],
                  "extensions": {
                    "code": "UNKNOWN_ITEM"
                  }
                },
                {
                  "message": "extra holds no item p1",
                  "path": [
                    "items",
                    2,
                    "extra"
                  ],
                  "extensions": {
                    "code": "UNKNOWN_ITEM"
                  }
                }
              ],
              "data": {
                "items": [
                  {
                    "id": "v1",
                    "extra": null
                  },
                  null,
                  {
                    "id": "v2",
                    "extra": null
                  }
                ],
                "alive": "yes"
              }
            }
            """);
    }
}
