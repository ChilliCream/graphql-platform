using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using HotChocolate.AspNetCore;
using HotChocolate.Execution;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using OperationRequest = HotChocolate.Transport.OperationRequest;

namespace HotChocolate.Fusion;

public sealed class DefaultSecurityTests : FusionTestBase
{
    private const string SimpleSchema =
        """
        type Query {
          field: String
        }
        """;

    private const string CyclicSchema =
        """
        type Query {
          human: Human
        }

        type Human {
          name: String
          relatives: [Human]
        }
        """;

    private const string CostlySchema =
        """
        directive @cost(weight: String!) on ARGUMENT_DEFINITION | ENUM | FIELD_DEFINITION | INPUT_FIELD_DEFINITION | OBJECT | SCALAR
        directive @listSize(assumedSize: Int, slicingArguments: [String!], sizedFields: [String!], requireOneSlicingArgument: Boolean = true) on FIELD_DEFINITION

        type Query {
          expensive: Expensive
        }

        type Expensive @cost(weight: "2000") {
          value: String
        }
        """;

    private const string CostlyQuery = "{ expensive { value } }";

    [Fact]
    public async Task DefaultSecurity_InProduction_IntrospectionIsDisabled()
    {
        // arrange
        using var server1 = CreateSourceSchema("A", SimpleSchema);

        // Override the test base's default Development environment with Production.
        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server1)],
            environmentName: Environments.Production);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        using var result = await client.PostAsync(
            "{ __schema { description } }",
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Introspection is not allowed for the current request.",
                  "locations": [
                    {
                      "line": 1,
                      "column": 3
                    }
                  ],
                  "extensions": {
                    "code": "HC0046",
                    "field": "__schema"
                  }
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task DefaultSecurity_InDevelopment_IntrospectionIsAllowed()
    {
        // arrange
        using var server1 = CreateSourceSchema("A", SimpleSchema);

        // FusionTestBase already defaults to Development.
        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server1)],
            configureGatewayBuilder: b => b.AddHttpRequestInterceptor<DefaultHttpRequestInterceptor>());

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        using var result = await client.PostAsync(
            "{ __schema { description } }",
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "__schema": {
                  "description": null
                }
              }
            }
            """);
    }

    [Fact]
    public async Task DefaultSecurity_Disabled_InProduction_IntrospectionIsAllowed()
    {
        // arrange
        using var server1 = CreateSourceSchema("A", SimpleSchema);

        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server1)],
            configureGatewayBuilder: b => b.AddHttpRequestInterceptor<DefaultHttpRequestInterceptor>(),
            environmentName: Environments.Production,
            disableDefaultSecurity: true);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        using var result = await client.PostAsync(
            "{ __schema { description } }",
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "__schema": {
                  "description": null
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task DefaultSecurity_FieldCycleDepthIsEnforced(string environment)
    {
        // arrange - 4 levels of `relatives` exceeds the default limit of 3
        using var server1 = CreateSourceSchema("A", CyclicSchema);

        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server1)],
            configureGatewayBuilder: b => b.AddHttpRequestInterceptor<DefaultHttpRequestInterceptor>(),
            environmentName: environment);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        using var result = await client.PostAsync(
            """
            {
              human {
                relatives {
                  relatives {
                    relatives {
                      relatives {
                        name
                      }
                    }
                  }
                }
              }
            }
            """,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Maximum allowed coordinate cycle depth was exceeded.",
                  "locations": [
                    {
                      "line": 6,
                      "column": 11
                    }
                  ],
                  "path": [
                    "human",
                    "relatives",
                    "relatives",
                    "relatives"
                  ],
                  "extensions": {
                    "code": "HC0087"
                  }
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task DefaultSecurity_Disabled_FieldCycleDepthIsNotEnforced()
    {
        // arrange
        using var server1 = CreateSourceSchema("A", CyclicSchema);

        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server1)],
            configureGatewayBuilder: b => b.AddHttpRequestInterceptor<DefaultHttpRequestInterceptor>(),
            disableDefaultSecurity: true);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        using var result = await client.PostAsync(
            """
            {
              human {
                relatives {
                  relatives {
                    relatives {
                      relatives {
                        name
                      }
                    }
                  }
                }
              }
            }
            """,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert - query passes validation and executes (no HC0087 error)
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        Assert.Equal(JsonValueKind.Undefined, response.Errors.ValueKind);
        Assert.Equal(JsonValueKind.Object, response.Data.ValueKind);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task DefaultSecurity_CostIsEnforced(string environment)
    {
        // arrange
        using var server1 = CreateSourceSchema("A", CostlySchema);

        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server1)],
            configureGatewayBuilder: b =>
            {
                b.AddHttpRequestInterceptor<DefaultHttpRequestInterceptor>();
                b.ModifyCostOptions(o => o.MaxTypeCost = 1_000);
            },
            environmentName: environment);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        using var result = await client.PostAsync(
            CostlyQuery,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchSnapshot(postFix: environment);
    }

    [CulturedFact(["en-US"])]
    public async Task Post_Should_ReturnSyntaxError_When_DocumentHasMoreNodesThanTheDefaultLimit()
    {
        // arrange
        using var server1 = CreateSourceSchema(
            "A",
            """
            type Query {
              field(values: [Int!]): String
            }
            """);

        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server1)],
            configureServices: services => services.Configure<TestServerOptions>(
                options => options.PreserveExecutionContext = true));

        var values = string.Join(" ", Enumerable.Repeat("1", count: 50_000));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        using var result = await client.PostAsync(
            $"{{ field(values: [{values}]) }}",
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Document contains more than 50,000 nodes. Parsing aborted.",
                  "locations": [
                    {
                      "line": 1,
                      "column": 100002
                    }
                  ],
                  "extensions": {
                    "code": "HC0011"
                  }
                }
              ]
            }
            """);
    }

    [CulturedFact(["en-US"])]
    public async Task Post_Should_ReturnSyntaxError_When_BatchHasMoreNodesThanTheDefaultLimit()
    {
        // arrange
        using var server1 = CreateSourceSchema("A", SimpleSchema);

        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server1)],
            configureServices: services => services.Configure<TestServerOptions>(
                options => options.PreserveExecutionContext = true),
            configureGatewayBuilder: b => b.ModifyServerOptions(
                o => o.Batching = AllowedBatching.All));

        var values = string.Join(" ", Enumerable.Repeat("1", count: 49_000));
        var operation = new OperationRequest($"{{ a(b: [{values}]) }}");

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        using var result = await client.SendAsync(
            new GraphQLHttpRequest(
                new OperationBatchRequest([.. Enumerable.Repeat(operation, count: 11)]),
                new Uri("http://localhost:5000/graphql")),
            TestContext.Current.CancellationToken);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The documents of the batch contain more than 500,000 nodes together. Parsing aborted.",
                  "locations": [
                    {
                      "line": 1,
                      "column": 19833
                    }
                  ],
                  "extensions": {
                    "code": "HC0011"
                  }
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task DefaultSecurity_Disabled_CostIsNotEnforced()
    {
        // arrange
        using var server1 = CreateSourceSchema("A", CostlySchema);

        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server1)],
            configureGatewayBuilder: b => b.AddHttpRequestInterceptor<DefaultHttpRequestInterceptor>(),
            disableDefaultSecurity: true);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        using var result = await client.PostAsync(
            CostlyQuery,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        Assert.Equal(JsonValueKind.Undefined, response.Errors.ValueKind);
        Assert.Equal(JsonValueKind.Object, response.Data.ValueKind);
    }

    [Fact]
    public async Task AllowOperationPlanRequests_True_With_OperationPlanHeader_Should_Include_OperationPlan()
    {
        // arrange
        using var server1 = CreateSourceSchema("A", SimpleSchema);

        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server1)],
            configureGatewayBuilder: b =>
            {
                b.ConfigureSchemaServices((_, s) =>
                {
                    s.RemoveAll<IHttpRequestInterceptor>();
                    s.AddSingleton<IHttpRequestInterceptor, DefaultHttpRequestInterceptor>();
                });
                b.ModifyRequestOptions(o => o.AllowOperationPlanRequests = true);
            });

        // act
        using var response = await SendQueryAsync(gateway, includeOperationPlanHeader: true);

        // assert
        response.MatchSnapshot();
    }

    [Fact]
    public async Task AllowOperationPlanRequests_False_With_OperationPlanHeader_Should_Omit_OperationPlan()
    {
        // arrange
        using var server1 = CreateSourceSchema("A", SimpleSchema);

        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server1)],
            configureGatewayBuilder: b =>
            {
                b.ConfigureSchemaServices((_, s) =>
                {
                    s.RemoveAll<IHttpRequestInterceptor>();
                    s.AddSingleton<IHttpRequestInterceptor, DefaultHttpRequestInterceptor>();
                });
                b.ModifyRequestOptions(o => o.AllowOperationPlanRequests = false);
            });

        // act
        using var response = await SendQueryAsync(gateway, includeOperationPlanHeader: true);

        // assert
        response.MatchSnapshot();
    }

    [Fact]
    public async Task AllowOperationPlanRequests_True_Without_OperationPlanHeader_Should_Omit_OperationPlan()
    {
        // arrange
        using var server1 = CreateSourceSchema("A", SimpleSchema);

        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server1)],
            configureGatewayBuilder: b =>
            {
                b.ConfigureSchemaServices((_, s) =>
                {
                    s.RemoveAll<IHttpRequestInterceptor>();
                    s.AddSingleton<IHttpRequestInterceptor, DefaultHttpRequestInterceptor>();
                });
                b.ModifyRequestOptions(o => o.AllowOperationPlanRequests = true);
            });

        // act
        using var response = await SendQueryAsync(gateway, includeOperationPlanHeader: false);

        // assert
        response.MatchSnapshot();
    }

    [Fact]
    public async Task AllowOperationPlanRequests_False_With_PerRequestOverride_And_OperationPlanHeader_Should_Include_OperationPlan()
    {
        // arrange
        using var server1 = CreateSourceSchema("A", SimpleSchema);

        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server1)],
            configureGatewayBuilder: b =>
            {
                b.ConfigureSchemaServices((_, s) =>
                {
                    s.RemoveAll<IHttpRequestInterceptor>();
                    s.AddSingleton<IHttpRequestInterceptor, AllowOperationPlanRequestInterceptor>();
                });
                b.ModifyRequestOptions(o => o.AllowOperationPlanRequests = false);
            });

        // act
        using var response = await SendQueryAsync(gateway, includeOperationPlanHeader: true);

        // assert
        response.MatchSnapshot();
    }

    [Fact]
    public async Task AllowOperationPlanRequests_False_With_PerRequestOverride_Without_OperationPlanHeader_Should_Omit_OperationPlan()
    {
        // arrange
        using var server1 = CreateSourceSchema("A", SimpleSchema);

        using var gateway = await CreateCompositeSchemaAsync(
            [("A", server1)],
            configureGatewayBuilder: b =>
            {
                b.ConfigureSchemaServices((_, s) =>
                {
                    s.RemoveAll<IHttpRequestInterceptor>();
                    s.AddSingleton<IHttpRequestInterceptor, AllowOperationPlanRequestInterceptor>();
                });
                b.ModifyRequestOptions(o => o.AllowOperationPlanRequests = false);
            });

        // act
        using var response = await SendQueryAsync(gateway, includeOperationPlanHeader: false);

        // assert
        response.MatchSnapshot();
    }

    private static Task<HttpResponseMessage> SendQueryAsync(Gateway gateway, bool includeOperationPlanHeader)
    {
        var httpClient = gateway.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost:5000/graphql");
        request.Content = new StringContent(
            """{"query":"{ field }"}""",
            Encoding.UTF8,
            "application/json");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/graphql-response+json"));

        if (includeOperationPlanHeader)
        {
            request.Headers.Add("Fusion-Operation-Plan", "1");
        }

        return httpClient.SendAsync(request);
    }

    private sealed class AllowOperationPlanRequestInterceptor : DefaultHttpRequestInterceptor
    {
        public override ValueTask OnCreateAsync(
            HttpContext context,
            IRequestExecutor requestExecutor,
            OperationRequestBuilder requestBuilder,
            CancellationToken cancellationToken)
        {
            requestBuilder.AllowOperationPlanRequest();

            return base.OnCreateAsync(context, requestExecutor, requestBuilder, cancellationToken);
        }
    }
}
