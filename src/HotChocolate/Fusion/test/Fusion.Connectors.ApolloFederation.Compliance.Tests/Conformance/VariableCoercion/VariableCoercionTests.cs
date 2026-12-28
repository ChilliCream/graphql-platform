using System.Text.Json;
using HotChocolate.Execution;

namespace HotChocolate.Fusion.Conformance.VariableCoercion;

[Trait("Category", "Conformance")]
public sealed class VariableCoercionTests
{
    private const string InputsSdl =
        """
        extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query {
          defaulted(input: Defaulted): String
          defaultedArgument(x: Int! = 1): String
          required(input: Required): String
          ratio(value: Float): String
          identify(id: ID!): String
          count(value: Int): String
        }

        input Defaulted {
          x: Int! = 1
          note: String
          tag: String
        }

        input Required {
          y: Int!
          note: String
        }
        """;

    [Fact]
    public async Task IntWithFraction_Should_ForwardTheInteger_When_VariableIsAnIntegralNumberWithFraction()
    {
        // arrange
        const string document =
            """
            query IntWithFraction($value: Int) {
              count(value: $value)
            }
            """;

        await using var gateway = await FusionGatewayBuilder.ComposeAsync(
            ("inputs", () => ScriptedSubgraph.BuildAsync(
                "inputs",
                InputsSdl,
                request => ScriptedReply.Json(EchoVariables(request)))));

        // act
        var result = await gateway.Executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(document)
                .SetVariableValues("""{"value": 1.0}""")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "count": "{\u0022value\u0022:1}"
              }
            }
            """);
    }

    private static string EchoVariables(ScriptedRequest request)
    {
        var variables = JsonSerializer.Serialize(request.Variables?.GetRawText() ?? "{}");
        return "{\"data\":{\"count\":" + variables + "}}";
    }
}
