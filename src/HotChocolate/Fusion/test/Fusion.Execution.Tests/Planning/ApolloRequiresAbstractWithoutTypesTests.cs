using System.Text;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion.Planning;

public sealed class ApolloRequiresAbstractWithoutTypesTests : FusionTestBase
{
    private const string SchemaA =
        """
        # name: a
        extend schema
          @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

        type Query { item: Item }

        type Item @key(fields: "id") { id: ID! info: Info }

        interface Info { value: Int }
        """;

    private const string SchemaB =
        """
        # name: b
        extend schema
          @link(
            url: "https://specs.apollo.dev/federation/v2.3"
            import: ["@key", "@external", "@requires"])

        type Item @key(fields: "id") {
          id: ID!
          info: Info @external
          total: Int @requires(fields: "info { value }")
        }

        interface Info { value: Int }
        """;

    [Fact]
    public void Plan_Should_RequireNullableRead_When_RequiredInterfaceHasNoImplementations()
    {
        // arrange
        var schema = ComposeSchema(SchemaA, SchemaB);

        // act
        var plan = PlanOperation(schema, "{ item { total } }");

        // assert
        MatchInline(
            plan,
            """
            id: c457f70e7fc1481c9aa9c872b397be96a7643e5840a96c41db814d9bff6ec94f
            operation:
              - document: |
                  {
                    item {
                      total
                      id @fusion__requirement
                      info @fusion__requirement {
                        __typename @fusion__requirement
                        value @fusion__requirement
                      }
                    }
                  }
                kind: Query
                id: "123456789101112"
                hash: "123456789101112"
                shortHash: "123456789101112"
            searchSpace: 1
            expandedNodes: 2
            nodes:
              - id: 1
                type: Operation
                schema: a
                operation:
                  name: Op_123456789101112_1
                  kind: Query
                  document: |
                    query Op_123456789101112_1 {
                      item {
                        id
                        info {
                          __typename
                          value
                        }
                      }
                    }
                  hash: 68ab6783ff3ab28ef9df6742ffd6640fba15e6d91824f5c233788c7f9423cba4
                  shortHash: 68ab6783
                  xxHash: 18351370248084948017
                resultSelectionSet: >-
                  { item { id info { __typename value } } }
              - id: 2
                type: ApolloOperation
                schema: b
                operation:
                  name: Op_123456789101112_2
                  kind: Query
                  document: |
                    query($representations: [_Any!]!) {
                      _entities(representations: $representations) {
                        ... on Item {
                          total
                        }
                      }
                    }
                  hash: bda49d3bc8db1d4090f449c43d0adfee5ea0c1ff2e174320c71bff35cdc4b136
                  shortHash: bda49d3b
                  xxHash: 11233079462556640846
                entityType: Item
                resultSelectionSet: >-
                  { total }
                source: $._entities
                target: $.item
                requirements:
                  - name: __fusion_1_id
                    type: ID!
                    path: $.item
                    selectionMap: >-
                      id
                  - name: __fusion_2_info
                    type: InfoInput_2075962902
                    path: $.item
                    selectionMap: >-
                      {
                        value: info.value
                      }
                dependencies:
                  - id: 1
            """);
    }

    [Theory]
    [InlineData(
        """{"data":{"item":{"id":"1","info":null}}}""",
        """{"data":{"item":{"total":null}}}""")]
    [InlineData(
        """{"data":{"item":{"id":"1","info":{}}}}""",
        """{"errors":[{"message":"Unexpected Execution Error","path":["item"]}],"data":"""
        + """{"item":{"total":null}}}""")]
    [InlineData(
        """{"data":{"item":{"id":"1","info":{"value":5}}}}""",
        """{"errors":[{"message":"Unexpected Execution Error","path":["item"]}],"data":"""
        + """{"item":{"total":null}}}""")]
    [InlineData(
        """{"data":{"item":{"id":"1","info":{"__typename":"Info","value":5}}}}""",
        """{"errors":[{"message":"Unexpected Execution Error","path":["item"]}],"data":"""
        + """{"item":{"total":null}}}""")]
    public async Task Execute_Should_NotRequestEntity_When_RequiredInterfaceHasNoImplementations(
        string responseA,
        string expected)
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        var requestsB = 0;
        var services = new ServiceCollection();
        services.AddHttpClient("a").ConfigurePrimaryHttpMessageHandler(
            () => new StaticResponseHandler(responseA));
        services.AddHttpClient("b").ConfigurePrimaryHttpMessageHandler(
            () => new StaticResponseHandler(
                """{"data":{"_entities":[{"total":29}]}}""",
                () => requestsB++));
        var endpoint = new Uri("http://localhost/graphql");
        services.AddGraphQLGateway()
            .AddInMemoryConfiguration(ComposeSchemaDocument(SchemaA, SchemaB))
            .AddHttpClientConfiguration("a", endpoint)
            .AddHttpClientConfiguration("b", endpoint);
        await using var provider = services.BuildServiceProvider();
        var executor = await provider.GetRequiredService<FusionRequestExecutorManager>()
            .GetExecutorAsync(cancellationToken: cancellationToken);

        // act
        await using var result = await executor.ExecuteAsync(
            "{ item { total } }",
            cancellationToken);

        // assert
        Assert.Equal(expected, result.ExpectOperationResult().ToJson(withIndentations: false));
        Assert.Equal(0, requestsB);
    }

    private sealed class StaticResponseHandler(string response, Action? onRequest = null)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            onRequest?.Invoke();
            return Task.FromResult(new HttpResponseMessage
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json")
            });
        }
    }
}
