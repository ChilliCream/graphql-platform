using System.Text;
using HotChocolate.Language;
using HotChocolate.Transport.Http;
using Microsoft.Extensions.DependencyInjection;
using OperationRequest = HotChocolate.Transport.OperationRequest;

namespace HotChocolate.Fusion;

public class NullConditionVariableTests : FusionTestBase
{
    private const string SourceSchema =
        """
        type Query {
          outer: Outer
        }

        type Outer {
          shop: Shop!
          foo: String
        }

        type Shop {
          name: String
          motto: String
        }
        """;

    [Fact]
    public async Task Query_Should_NullTheShopOnly_When_ErrorHandlingModeIsNull()
    {
        // arrange
        using var server = CreateSourceSchema("A", SourceSchema);

        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server)],
            configureGatewayBuilder: builder =>
                builder.ModifyRequestOptions(o =>
                {
                    o.DefaultErrorHandlingMode = ErrorHandlingMode.Null;
                    o.AllowOperationPlanRequests = false;
                }));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            "query($v: Boolean = true) { outer { shop { name @include(if: $v) motto } } }",
            variables: new Dictionary<string, object?> { ["v"] = null });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "outer": {
                  "shop": null
                }
              },
              "errors": [
                {
                  "message": "Variable \"$v\" provided to non-null argument \"if\" of \"@include\" must not be null.",
                  "path": [
                    "outer",
                    "shop"
                  ]
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task Query_Should_NullTheOuterObject_When_ConditionIndexIsAbove63()
    {
        // arrange
        const int conditionCount = 65;

        using var server = CreateSourceSchema("A", SourceSchema);
        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server)],
            configureGatewayBuilder: builder =>
                builder.ModifyRequestOptions(o => o.AllowOperationPlanRequests = false));

        var variables = new Dictionary<string, object?>();

        for (var i = 0; i < conditionCount; i++)
        {
            variables.Add($"v{i}", i == conditionCount - 1 ? null : true);
        }

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(CreateDocument(conditionCount), variables: variables);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "outer": null
              },
              "errors": [
                {
                  "message": "Variable \"$v64\" provided to non-null argument \"if\" of \"@include\" must not be null.",
                  "path": [
                    "outer"
                  ]
                }
              ]
            }
            """);
    }

    private static string CreateDocument(int conditionCount)
    {
        var sourceText = new StringBuilder();
        sourceText.Append("query(");

        for (var i = 0; i < conditionCount; i++)
        {
            sourceText.Append($"$v{i}: Boolean = true ");
        }

        sourceText.Append(") { outer { plain: foo");

        for (var i = 0; i < conditionCount; i++)
        {
            sourceText.Append($" f{i}: foo @include(if: $v{i})");
        }

        sourceText.Append(" } }");
        return sourceText.ToString();
    }
}
