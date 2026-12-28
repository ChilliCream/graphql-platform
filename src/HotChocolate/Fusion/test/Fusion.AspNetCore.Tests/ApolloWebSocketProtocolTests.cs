using HotChocolate.Transport.Sockets;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class ApolloWebSocketProtocolTests : FusionTestBase
{
    [Fact]
    public async Task Start_Should_ReturnError_When_DocumentHasMoreNodesThanAllowed()
    {
        // arrange
        using var server = CreateSourceSchema(
            "A",
            """
            type Query {
                field: String
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server)],
            configureGatewayBuilder: b => b.ModifyParserOptions(o => o.MaxAllowedNodes = 6));

        using var client = await SubscriptionWebSocketClient.ConnectAsync(
            gateway.CreateWebSocketClient(),
            protocol: WellKnownProtocols.GraphQL_WS);
        await client.InitializeAsync();

        // act
        await client.SendAsync(
            """
            { "type": "start", "id": "abc", "payload": { "query": "{ a: field b: field }" } }
            """);

        // assert
        var message = await client.ReceiveAsync();
        message.MatchInlineSnapshot(
            """
            {
              "id": "abc",
              "type": "error",
              "payload": {
                "message": "Document contains more than 6 nodes. Parsing aborted.",
                "locations": [
                  {
                    "line": 1,
                    "column": 12
                  }
                ]
              }
            }
            """);
    }
}
