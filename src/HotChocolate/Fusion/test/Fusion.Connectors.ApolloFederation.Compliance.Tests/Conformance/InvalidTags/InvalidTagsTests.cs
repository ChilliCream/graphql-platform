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

    [Fact]
    public async Task UnknownTag_Should_NullOnlyTheItem_When_TypenameNamesNoType()
    {
        // arrange
        const string reply =
            """
            {"data":{"unknownTagged":[{"__typename":"Visible","id":"v1","common":"common-v1"},{"__typename":"Ghost","id":"x1","common":"common-x1"},{"__typename":"Visible","id":"v2","common":"common-v2"}],"alive":"yes"}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(reply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query UnknownTag { unknownTagged { __typename id common } alive }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Cannot resolve the runtime type of the abstract type 'Item'.",
                  "path": [
                    "unknownTagged",
                    1
                  ]
                }
              ],
              "data": {
                "unknownTagged": [
                  {
                    "__typename": "Visible",
                    "id": "v1",
                    "common": "common-v1"
                  },
                  null,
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

    [Fact]
    public async Task InvalidTag_Should_NullOnlyTheItem_When_TypenameNamesNoPossibleType()
    {
        // arrange
        const string reply =
            """
            {"data":{"invalidTagged":[{"__typename":"Visible","id":"v1","common":"common-v1"},{"__typename":"Boxed","id":"x1","common":"common-x1"},{"__typename":"Visible","id":"v2","common":"common-v2"}],"alive":"yes"}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(reply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query InvalidTag { invalidTagged { __typename id common } alive }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Cannot resolve the runtime type of the abstract type 'Item'.",
                  "path": [
                    "invalidTagged",
                    1
                  ]
                }
              ],
              "data": {
                "invalidTagged": [
                  {
                    "__typename": "Visible",
                    "id": "v1",
                    "common": "common-v1"
                  },
                  null,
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

    [Fact]
    public async Task NonstringTag_Should_NullOnlyTheItem_When_TypenameIsNotAString()
    {
        // arrange
        const string reply =
            """
            {"data":{"nonstringTagged":[{"__typename":"Visible","id":"v1","common":"common-v1"},{"__typename":42,"id":"x1","common":"common-x1"},{"__typename":"Visible","id":"v2","common":"common-v2"}],"alive":"yes"}}
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync(
                "catalog",
                CatalogSdl,
                _ => ScriptedReply.Json(reply))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query NonstringTag { nonstringTagged { __typename id common } alive }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Cannot resolve the runtime type of the abstract type 'Item'.",
                  "path": [
                    "nonstringTagged",
                    1
                  ]
                }
              ],
              "data": {
                "nonstringTagged": [
                  {
                    "__typename": "Visible",
                    "id": "v1",
                    "common": "common-v1"
                  },
                  null,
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
