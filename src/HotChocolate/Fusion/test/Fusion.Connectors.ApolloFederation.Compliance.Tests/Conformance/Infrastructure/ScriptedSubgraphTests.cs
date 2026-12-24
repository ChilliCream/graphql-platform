using System.Text;

namespace HotChocolate.Fusion.Conformance;

[Trait("Category", "Conformance")]
public sealed class ScriptedSubgraphTests
{
    [Fact]
    public async Task BuildAsync_Should_CallTheReplyFunction_When_QueryTextContainsTheProbeFieldName()
    {
        // arrange
        await using var host = await ScriptedSubgraph.BuildAsync(
            "test",
            "type Query { field: String }",
            _ => ScriptedReply.Json("{\"data\":{\"scripted\":true}}"));
        using var client = host.CreateClient();
        using var content = new StringContent(
            """{"query":"{ lookup(id: \"_service\") { id } }"}""",
            Encoding.UTF8,
            "application/json");

        // act
        using var response = await client.PostAsync("/graphql", content, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("{\"data\":{\"scripted\":true}}", body);
    }

    [Fact]
    public async Task BuildAsync_Should_AnswerTheSdl_When_QueryIsTheSdlProbe()
    {
        // arrange
        await using var host = await ScriptedSubgraph.BuildAsync(
            "test",
            "type Query { field: String }",
            _ => ScriptedReply.Json("{\"data\":{\"scripted\":true}}"));
        using var client = host.CreateClient();
        using var content = new StringContent(
            """{"query":"{ _service { sdl } }"}""",
            Encoding.UTF8,
            "application/json");

        // act
        using var response = await client.PostAsync("/graphql", content, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // assert
        body.MatchInlineSnapshot("""{"data":{"_service":{"sdl":"type Query { field: String }"}}}""");
    }
}
