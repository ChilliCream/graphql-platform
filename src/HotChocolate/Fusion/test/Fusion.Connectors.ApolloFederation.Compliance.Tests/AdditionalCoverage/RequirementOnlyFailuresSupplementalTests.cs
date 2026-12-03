using System.Text.Json;
using HotChocolate.Execution;
using HotChocolate.Fusion.Conformance;
using HotChocolate.Fusion.Conformance.HiddenRowConsumer;
using HotChocolate.Fusion.Conformance.RequiresErasure;

namespace HotChocolate.Fusion.AdditionalCoverage;

[Trait("Category", "Supplemental")]
public sealed class RequirementOnlyFailuresSupplementalTests
{
    [Fact]
    public async Task Execute_Should_FailTheDependentAndKeepTheProduct_When_NonNullRequirementIsNull()
    {
        // arrange
        List<string> received = [];
        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("products", () => ScriptedSubgraph.BuildAsync("products", RequiresErasureTests.ProductsSdl,
                _ => ScriptedReply.Json(RequiresErasureTests.ProductsReply))),
            ("metrics", () => ScriptedSubgraph.BuildAsync("metrics", RequiresErasureTests.MetricsSdl,
                _ => ScriptedReply.Json("""{"data":{"_entities":[{"weight":10},{"weight":null},{"weight":30}]}}"""))),
            ("shipping", () => ScriptedSubgraph.BuildAsync("shipping", RequiresErasureTests.ShippingSdl,
                request =>
                {
                    received.AddRange(request.Variables!.Value.GetProperty("representations")
                        .EnumerateArray().Select(r => r.GetProperty("sku").GetString()!));
                    return ScriptedReply.Json(RequiresErasureTests.AnswerEstimates(request));
                })));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New().SetDocument("{ products { sku name estimate } }").Build(),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(["A", "C"], received);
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

    [Fact]
    public async Task Execute_Should_ReportNoError_When_RequirementOnlyListHoldsFailedElements()
    {
        // arrange
        const string reply = """{"errors":[{"message":"neighbor p1 is unavailable","path":["shown","neighbors",0]},{"message":"common is unavailable for p2","path":["shown","neighbors",1,"common"]}],"data":{"shown":{"id":"v1","neighbors":[null,null,{"__typename":"Visible","id":"v2","common":"common-v2"}]}}}""";
        await using var gateway = await CreateNeighborGateway(reply, false);

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New().SetDocument("{ shown { id neighborCount } }").Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "shown": {
                  "id": "v1",
                  "neighborCount": 1
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_FailTheDependent_When_RequirementOnlyListHoldsNullAtNonNullElement()
    {
        // arrange
        const string reply = """{"data":{"shown":{"id":"v1","neighbors":[null,{"__typename":"Visible","id":"v2","common":"common-v2"}]}}}""";
        await using var gateway = await CreateNeighborGateway(reply, true);

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New().SetDocument("{ shown { id neighborCount } }").Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "A value that this field requires is not available.",
                  "path": [
                    "shown",
                    "neighborCount"
                  ]
                }
              ],
              "data": {
                "shown": {
                  "id": "v1",
                  "neighborCount": null
                }
              }
            }
            """);
    }

    private static Task<FusionGateway> CreateNeighborGateway(string reply, bool nonNullElements)
    {
        var catalog = nonNullElements ? HiddenRowConsumerTests.CatalogSdl.Replace("[Item]", "[Item!]") : HiddenRowConsumerTests.CatalogSdl;
        var stats = nonNullElements ? HiddenRowConsumerTests.StatsSdl.Replace("[Item]", "[Item!]") : HiddenRowConsumerTests.StatsSdl;
        return FusionGatewayBuilder.ComposeAsync(
            ("catalog", () => ScriptedSubgraph.BuildAsync("catalog", catalog, _ => ScriptedReply.Json(reply))),
            ("stats", () => ScriptedSubgraph.BuildAsync("stats", stats, request =>
            {
                var counts = request.Variables!.Value.GetProperty("representations").EnumerateArray()
                    .Select(r => r.GetProperty("neighbors").EnumerateArray()
                        .Count(n => n.ValueKind is JsonValueKind.Object && n.GetProperty("common").ValueKind is JsonValueKind.String)).ToArray();
                return ScriptedReply.Json(JsonSerializer.Serialize(new { data = new { _entities = counts.Select(count => new { neighborCount = count }) } }));
            })));
    }
}
