using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.InvalidTags;

[Trait("Category", "Conformance")]
public sealed class InvalidTagsTests
{
    private const string CatalogSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])
        interface Item { id: ID! common: String }
        type Visible implements Item @key(fields: "id") { id: ID! common: String }
        type Other implements Item { id: ID! common: String }
        type Boxed { id: ID! common: String }
        type Query { list: [Item] unknownTagged: [Item] invalidTagged: [Item] nonstringTagged: [Item] boxed: Boxed alive: String }
        """;

    [Fact]
    public async Task Control_Should_ReturnEveryItem_When_TagsAreValid()
    {
        // arrange
        const string reply =
            """
            {"data":{"list":[{"__typename":"Visible","id":"v1","common":"common-v1"},{"__typename":"Other","id":"x1","common":"common-x1"},{"__typename":"Visible","id":"v2","common":"common-v2"}],"alive":"yes"}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(reply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query Control { list { __typename id common } alive }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "list": [
                  {
                    "__typename": "Visible",
                    "id": "v1",
                    "common": "common-v1"
                  },
                  {
                    "__typename": "Other",
                    "id": "x1",
                    "common": "common-x1"
                  },
                  {
                    "__typename": "Visible",
                    "id": "v2",
                    "common": "common-v2"
                  }
                ],
                "alive": "yes"
              }
            }
            """);
    }
}
