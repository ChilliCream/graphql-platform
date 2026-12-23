#if !NET11_0_OR_GREATER
using System.Net.Http.Json;
#endif
using System.Net;
using System.Text;
using System.Text.Json;
using HotChocolate.AspNetCore.Formatters;
using HotChocolate.AspNetCore.Instrumentation;
using HotChocolate.AspNetCore.Tests.Utilities;
using HotChocolate.Execution;
using HotChocolate.Text.Json;
using HotChocolate.Transport.Formatters;
using HotChocolate.Transport.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.AspNetCore;

public sealed class HttpPostMiddlewareTests(TestServerFactory serverFactory)
    : ServerTestBase(serverFactory)
{
    private const string CreateReviewMutation =
        "mutation { createReview(episode: NEW_HOPE, review: { stars: 5 }) { stars } }";

    private static readonly Uri s_url = new("http://localhost:5000/graphql");

    [Fact]
    public async Task Simple_IsAlive_Test()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result = await server.PostAsync(
            new ClientQueryRequest { Query = "{ __typename }" });

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task LimitTokenCount_Success()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQL()
                .ModifyParserOptions(o => o.MaxAllowedNodes = 6));

        // act
        var result = await server.PostAsync(
            new ClientQueryRequest { Query = "{ s: __typename }" });

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task LimitTokenCount_Fail()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .ModifyParserOptions(o => o.MaxAllowedNodes = 6));

        // act
        var result = await server.PostAsync(
            new ClientQueryRequest { Query = "{ s: __typename t: __typename }" });

        // assert
        result.MatchSnapshot();
    }

    [CulturedFact(["en-US"])]
    public async Task Post_Should_ReturnBadRequest_When_DocumentHasMoreNodesThanTheDefaultLimit()
    {
        // arrange
        var server = CreateStarWarsServer();
        server.PreserveExecutionContext = true;
        var episodes = string.Join(" ", Enumerable.Repeat("JEDI", count: 50_000));

        // act
        var result = await server.PostAsync(
            new ClientQueryRequest { Query = $"{{ heroes(episodes: [{episodes}]) {{ name }} }}" });

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "ContentType": "application/graphql-response+json; charset=utf-8",
              "StatusCode": "BadRequest",
              "Data": null,
              "Errors": [
                {
                  "message": "Document contains more than 50,000 nodes. Parsing aborted.",
                  "locations": [
                    {
                      "line": 1,
                      "column": 249981
                    }
                  ],
                  "extensions": {
                    "code": "HC0011"
                  }
                }
              ],
              "Extensions": null
            }
            """);
    }

    [Fact]
    public async Task Post_Should_ReturnBadRequest_When_BatchHasMoreNodesThanAllowed()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .ModifyServerOptions(o => o.Batching = AllowedBatching.RequestBatching)
                .ModifyParserOptions(o => o.MaxAllowedNodesPerBatch = 11));

        // act
        var result = await server.PostAsync(
            """
            [{ "query": "{ a: __typename }" }, { "query": "{ b: __typename }" }]
            """);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "ContentType": "application/graphql-response+json; charset=utf-8",
              "StatusCode": "BadRequest",
              "Data": null,
              "Errors": [
                {
                  "message": "The documents of the batch contain more than 11 nodes together. Parsing aborted.",
                  "locations": [
                    {
                      "line": 1,
                      "column": 6
                    }
                  ],
                  "extensions": {
                    "code": "HC0011"
                  }
                }
              ],
              "Extensions": null
            }
            """);
    }

    [CulturedFact(["en-US"])]
    public async Task Post_Should_ReturnBadRequest_When_BatchHasMoreNodesThanTheDefaultLimit()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .ModifyServerOptions(o => o.Batching = AllowedBatching.RequestBatching));
        server.PreserveExecutionContext = true;
        var values = string.Join(" ", Enumerable.Repeat("1", count: 49_000));
        var request = $$"""{ "query": "{ a(b: [{{values}}]) }" }""";
        var batch = $"[{string.Join(",", Enumerable.Repeat(request, count: 11))}]";

        // act
        var result = await server.PostAsync(batch);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "ContentType": "application/graphql-response+json; charset=utf-8",
              "StatusCode": "BadRequest",
              "Data": null,
              "Errors": [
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
              ],
              "Extensions": null
            }
            """);
    }

    [Fact]
    public async Task MapGraphQLHttp_Simple_IsAlive_Test()
    {
        // arrange
        var server = CreateServer(endpoint => endpoint.MapGraphQLHttp());

        // act
        var result = await server.PostAsync(
            new ClientQueryRequest { Query = "{ __typename }" });

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Serialize_Payload_With_Whitespaces()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: sc => sc.AddGraphQLServer().AddHttpResponseFormatter(indented: true));

        // act
        var result = await server.PostRawAsync(
            new ClientQueryRequest { Query = "{ __typename }" });

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Serialize_Payload_Without_Extra_Whitespaces()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: sc => sc.AddGraphQLServer().AddHttpResponseFormatter(indented: false));

        // act
        var result = await server.PostRawAsync(
            new ClientQueryRequest { Query = "{ __typename }" });

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Simple_IsAlive_Test_On_Non_GraphQL_Path()
    {
        // arrange
        var server = CreateStarWarsServer("/foo");

        // act
        var result = await server.PostAsync(
            new ClientQueryRequest { Query = "{ __typename }" },
            "/foo");

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task SingleRequest_GetHeroName()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result =
            await server.PostAsync(
                new ClientQueryRequest
                {
                    Query =
                        """
                        {
                            hero {
                                name
                            }
                        }
                        """
                });

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Post_Should_ExecuteSentQuery_When_PreviousRequestSentDocumentId()
    {
        // arrange
        var server = CreateStarWarsServer();

        await server.PostAsync(
            new ClientQueryRequest
            {
                Id = "acb8d5d513c260b3cef3e3a12b0e29af",
                Query = "{ __typename }"
            });

        // act
        var result = await server.PostAsync(new ClientQueryRequest { Query = "{ hero { name } }" });

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "ContentType": "application/graphql-response+json; charset=utf-8",
              "StatusCode": "OK",
              "Data": {
                "hero": {
                  "name": "R2-D2"
                }
              },
              "Errors": null,
              "Extensions": null
            }
            """);
    }

    [Fact]
    public async Task SingleRequest_GetHeroName_Casing_Is_Preserved()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result =
            await server.PostAsync(
                new ClientQueryRequest
                {
                    Query =
                        """
                        {
                            HERO: hero {
                                name
                            }
                        }
                        """
                });

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task SingleRequest_GetHeroName_With_EnumVariable()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result =
            await server.PostAsync(
                new ClientQueryRequest
                {
                    Query =
                        """
                        query ($episode: Episode!) {
                            hero(episode: $episode) {
                                name
                            }
                        }
                        """,
                    Variables = new Dictionary<string, object?> { { "episode", "NEW_HOPE" } }
                });

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Override_OnWriteResponseHeaders()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s.AddGraphQLServer().AddHttpResponseFormatter<CustomFormatter>());

        // act
        var result =
            await server.PostHttpAsync(
                new ClientQueryRequest
                {
                    Query =
                        """
                        query ($episode: Episode!) {
                            hero(episode: $episode) {
                                name
                            }
                        }
                        """,
                    Variables = new Dictionary<string, object?> { { "episode", "NEW_HOPE" } }
                });

        // assert
        result.MatchInlineSnapshot(
            """
            Headers:
            Vary: Accept
            abc: def
            Content-Type: application/graphql-response+json; charset=utf-8
            Content-Length: 34
            -------------------------->
            Status Code: OK
            -------------------------->
            {"data":{"hero":{"name":"R2-D2"}}}
            """);
    }

    private sealed class CustomFormatter : DefaultHttpResponseFormatter
    {
        protected override void OnWriteResponseHeaders(
            OperationResult result,
            FormatInfo format,
            IHeaderDictionary headers)
        {
            headers.TryAdd("abc", "def");
        }
    }

    [Fact]
    public async Task SingleRequest_GetHumanName_With_StringVariable()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result =
            await server.PostAsync(
                new ClientQueryRequest
                {
                    Query =
                        """
                        query h($id: String!) {
                            human(id: $id) {
                                name
                            }
                        }
                        """,
                    Variables = new Dictionary<string, object?> { { "id", "1000" } }
                });

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Single_Diagnostic_Listener_Is_Triggered()
    {
        // arrange
        var listenerA = new TestListener();

        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .AddDiagnosticEventListener(_ => listenerA));

        // act
        await server.PostRawAsync(
            new ClientQueryRequest
            {
                Query =
                    """
                    {
                        ... @defer {
                            wait(m: 300)
                        }
                        hero(episode: NEW_HOPE) {
                            name
                            ... on Droid @defer(label: "my_id") {
                                id
                            }
                        }
                    }
                    """
            });

        // assert
        Assert.True(listenerA.Triggered);
    }

    [Fact]
    public async Task Aggregate_Diagnostic_All_Listeners_Are_Triggered()
    {
        // arrange
        var listenerA = new TestListener();
        var listenerB = new TestListener();

        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .AddDiagnosticEventListener(_ => listenerA)
                .AddDiagnosticEventListener(_ => listenerB));

        // act
        await server.PostRawAsync(
            new ClientQueryRequest
            {
                Query =
                    """
                    {
                        ... @defer {
                            wait(m: 300)
                        }
                        hero(episode: NEW_HOPE) {
                            name
                            ... on Droid @defer(label: "my_id") {
                                id
                            }
                        }
                    }
                    """
            });

        // assert
        Assert.True(listenerA.Triggered);
        Assert.True(listenerB.Triggered);
    }

    [Fact]
    public async Task SingleRequest_CreateReviewForEpisode_With_ObjectVariable()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result =
            await server.PostAsync(
                new ClientQueryRequest
                {
                    Query =
                        """
                        mutation CreateReviewForEpisode(
                            $ep: Episode!
                            $review: ReviewInput!) {
                            createReview(episode: $ep, review: $review) {
                                stars
                                commentary
                            }
                        }
                        """,
                    Variables = new Dictionary<string, object?>
                    {
                        { "ep", "EMPIRE" },
                        {
                            "review",
                            new Dictionary<string, object>
                            {
                                { "stars", 5 }, { "commentary", "This is a great movie!" }
                            }
                        }
                    }
                });

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task SingleRequest_CreateReviewForEpisode_Omit_NonNull_Variable()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result =
            await server.PostAsync(
                new ClientQueryRequest
                {
                    Query =
                        """
                        mutation CreateReviewForEpisode(
                            $ep: Episode!
                            $review: ReviewInput!) {
                            createReview(episode: $ep, review: $review) {
                                stars
                                commentary
                            }
                        }
                        """,
                    Variables = new Dictionary<string, object?>
                    {
                        {
                            "review",
                            new Dictionary<string, object?>
                            {
                                { "stars", 5 }, { "commentary", "This is a great movie!" }
                            }
                        }
                    }
                });

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task SingleRequest_CreateReviewForEpisode_Variables_In_ObjectValue()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result =
            await server.PostAsync(
                new ClientQueryRequest
                {
                    Query =
                        """
                        mutation CreateReviewForEpisode(
                            $ep: Episode!
                            $stars: Int!
                            $commentary: String!) {
                            createReview(episode: $ep, review: {
                                stars: $stars
                                commentary: $commentary
                            } ) {
                                stars
                                commentary
                            }
                        }
                        """,
                    Variables = new Dictionary<string, object?>
                    {
                        { "ep", "EMPIRE" },
                        { "stars", 5 },
                        { "commentary", "This is a great movie!" }
                    }
                });

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task SingleRequest_CreateReviewForEpisode_Variables_Unused()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result =
            await server.PostAsync(
                new ClientQueryRequest
                {
                    Query =
                        """
                        mutation CreateReviewForEpisode(
                            $ep: Episode!
                            $stars: Int!
                            $commentary: String!
                            $foo: Float) {
                            createReview(episode: $ep, review: {
                                stars: $stars
                                commentary: $commentary
                            } ) {
                                stars
                                commentary
                            }
                        }
                        """,
                    Variables = new Dictionary<string, object?>
                    {
                        { "ep", "EMPIRE" },
                        { "stars", 5 },
                        { "commentary", "This is a great movie!" }
                    }
                });

        // assert
        result.MatchSnapshot();
    }

    [InlineData("a")]
    [InlineData("b")]
    [Theory]
    public async Task SingleRequest_Execute_Specific_Operation(
        string operationName)
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result =
            await server.PostAsync(
                new ClientQueryRequest
                {
                    Query =
                        """
                        query a {
                            a: hero {
                                name
                            }
                        }

                        query b {
                            b: hero {
                                name
                            }
                        }
                        """,
                    OperationName = operationName
                });

        // assert
        result.MatchSnapshot(operationName);
    }

    [Fact]
    public async Task SingleRequest_ValidationError()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result =
            await server.PostAsync(
                new ClientQueryRequest
                {
                    Query =
                        """
                        {
                            hero(episode: $episode) {
                                name
                            }
                        }
                        """,
                    Variables = new Dictionary<string, object?> { { "episode", "NEW_HOPE" } }
                });

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task SingleRequest_SyntaxError()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result =
            await server.PostAsync(
                new ClientQueryRequest
                {
                    Query =
                        """
                        {
                            ähero {
                                name
                            }
                        }
                        """
                });

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task SingleRequest_Double_Variable()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result =
            await server.PostAsync(
                new ClientQueryRequest
                {
                    Query =
                        """
                        query ($d: Float) {
                             double_arg(d: $d)
                        }
                        """,
                    Variables = new Dictionary<string, object?> { { "d", 1.539 } }
                },
                "/arguments");

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task SingleRequest_Double_Max_Variable()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result =
            await server.PostAsync(
                new ClientQueryRequest
                {
                    Query =
                        """
                        query ($d: Float) {
                             double_arg(d: $d)
                        }
                        """,
                    Variables = new Dictionary<string, object?> { { "d", double.MaxValue } }
                },
                "/arguments");

        // assert
        new { double.MaxValue, result }.MatchSnapshot();
    }

    [Fact]
    public async Task SingleRequest_Double_Min_Variable()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result =
            await server.PostAsync(
                new ClientQueryRequest
                {
                    Query =
                        """
                        query ($d: Float) {
                             double_arg(d: $d)
                        }
                        """,
                    Variables = new Dictionary<string, object?> { { "d", double.MinValue } }
                },
                "/arguments");

        // assert
        new { double.MinValue, result }.MatchSnapshot();
    }

    [Fact]
    public async Task SingleRequest_Decimal_Max_Variable()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result =
            await server.PostAsync(
                new ClientQueryRequest
                {
                    Query =
                        """
                        query ($d: Decimal) {
                             decimal_arg(d: $d)
                        }
                        """,
                    Variables = new Dictionary<string, object?> { { "d", decimal.MaxValue } }
                },
                "/arguments");

        // assert
        new { decimal.MaxValue, result }.MatchSnapshot();
    }

    [Fact]
    public async Task SingleRequest_Decimal_Min_Variable()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result =
            await server.PostAsync(
                new ClientQueryRequest
                {
                    Query =
                        """
                        query ($d: Decimal) {
                             decimal_arg(d: $d)
                        }
                        """,
                    Variables = new Dictionary<string, object?> { { "d", decimal.MinValue } }
                },
                "/arguments");

        // assert
        new { decimal.MinValue, result }.MatchSnapshot();
    }

    [Fact]
    public async Task SingleRequest_Incomplete()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result = await server.PostAsync("{ \"query\":    ");

        // assert
        result.MatchSnapshot();
    }

    [InlineData("{}", 1)]
    [InlineData("{ }", 2)]
    [InlineData("{\n}", 3)]
    [InlineData("{\r\n}", 4)]
    [Theory]
    public async Task SingleRequest_Empty(string request, int id)
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result = await server.PostAsync(request);

        // assert
        result.MatchSnapshot(id);
    }

    [InlineData("[]", 1)]
    [InlineData("[ ]", 2)]
    [InlineData("[\n]", 3)]
    [InlineData("[\r\n]", 4)]
    [Theory]
    public async Task BatchRequest_Empty(string request, int id)
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result = await server.PostAsync(request);

        // assert
        result.MatchSnapshot(id);
    }

    [Fact]
    public async Task EmptyRequest()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var result = await server.PostAsync(string.Empty);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Ensure_Middleware_Mapping()
    {
        // arrange
        var server = CreateStarWarsServer("/foo");

        // act
        var result = await server.PostAsync(string.Empty);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Throw_Custom_GraphQL_Error()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s.AddGraphQLServer()
                .AddHttpRequestInterceptor<ErrorRequestInterceptor>());

        // act
        var result =
            await server.PostAsync(
                new ClientQueryRequest
                {
                    Query =
                        """
                        {
                            hero {
                                name
                            }
                        }
                        """
                });

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Strip_Null_Values_Variant_1()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s.AddGraphQLServer().AddHttpResponseFormatter(
                _ => new DefaultHttpResponseFormatter(
                    new HttpResponseFormatterOptions
                    {
                        Json = new JsonResultFormatterOptions
                        {
                            NullIgnoreCondition = JsonNullIgnoreCondition.Fields
                        }
                    })));
        var client = server.CreateClient();

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __schema { description } }" });

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        // expected response content-type: application/json
        // expected status code: 200
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                """
                Headers:
                Vary: Accept
                Content-Type: application/graphql-response+json; charset=utf-8
                Content-Length: 24
                -------------------------->
                Status Code: OK
                -------------------------->
                {"data":{"__schema":{}}}
                """);
    }

    [Fact]
    public async Task Strip_Null_Values_Variant_2()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s.AddGraphQLServer().AddHttpResponseFormatter(
                new HttpResponseFormatterOptions
                {
                    Json = new JsonResultFormatterOptions { NullIgnoreCondition = JsonNullIgnoreCondition.Fields }
                }));
        var client = server.CreateClient();

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __schema { description } }" });

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        // expected response content-type: application/json
        // expected status code: 200
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                """
                Headers:
                Vary: Accept
                Content-Type: application/graphql-response+json; charset=utf-8
                Content-Length: 24
                -------------------------->
                Status Code: OK
                -------------------------->
                {"data":{"__schema":{}}}
                """);
    }

    [Fact]
    public async Task Strip_Null_Elements()
    {
        // arrange
        var url = new Uri("http://localhost:5000/test");

        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer("test")
                .AddQueryType<NullListQuery>()
                .AddHttpResponseFormatter(
                    new HttpResponseFormatterOptions
                    {
                        Json = new JsonResultFormatterOptions { NullIgnoreCondition = JsonNullIgnoreCondition.Lists }
                    }));
        var client = server.CreateClient();

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ nullValues }" });

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        // expected response content-type: application/json
        // expected status code: 200
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                """
                Headers:
                Vary: Accept
                Content-Type: application/graphql-response+json; charset=utf-8
                Content-Length: 31
                -------------------------->
                Status Code: OK
                -------------------------->
                {"data":{"nullValues":["abc"]}}
                """);
    }

    [Fact]
    public async Task VariableBatch_Should_ReportReasonToDiagnostics_When_BatchingIsDisabled()
    {
        // arrange
        var listener = new RecordingListener();
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .AddDiagnosticEventListener(_ => listener)
                .ModifyServerOptions(o => o.Batching = AllowedBatching.None));

        // act
        var result = await server.PostAsync(
            """
            {
              "query": "query($episode: Episode!) { hero(episode: $episode) { name } }",
              "variables": [{ "episode": "NEW_HOPE" }, { "episode": "EMPIRE" }]
            }
            """);

        // assert
        var diagnosticError = Assert.Single(listener.Errors);
        Assert.Equal(
            "Variable batching is disabled. Enable it with GraphQLServerOptions.Batching.",
            diagnosticError.Message);
        Assert.NotNull(result.Errors);
        var responseError = Assert.Single(result.Errors);
        Assert.Equal("Invalid GraphQL Request.", responseError["message"]);
    }

    [Fact]
    public async Task VariableBatch_Should_ReportBatchSizeToDiagnostics_When_MaxSizeIsExceeded()
    {
        // arrange
        var listener = new RecordingListener();
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .AddDiagnosticEventListener(_ => listener)
                .ModifyServerOptions(o => o.MaxBatchSize = 1));

        // act
        var result = await server.PostAsync(
            """
            {
              "query": "query($episode: Episode!) { hero(episode: $episode) { name } }",
              "variables": [{ "episode": "NEW_HOPE" }, { "episode": "EMPIRE" }]
            }
            """);

        // assert
        var diagnosticError = Assert.Single(listener.Errors);
        Assert.Equal(
            "The batch size exceeds the maximum allowed batch size of 1.",
            diagnosticError.Message);
        Assert.NotNull(result.Errors);
        var responseError = Assert.Single(result.Errors);
        Assert.Equal(
            "The batch size exceeds the maximum allowed batch size of 1.",
            responseError["message"]);
    }

    [Fact]
    public async Task RequestBatch_Should_ReportReasonToDiagnostics_When_BatchingIsDisabled()
    {
        // arrange
        var listener = new RecordingListener();
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .AddDiagnosticEventListener(_ => listener)
                .ModifyServerOptions(o => o.Batching = AllowedBatching.None));

        // act
        var result = await server.PostAsync(
            """
            [
              { "query": "{ hero(episode: NEW_HOPE) { name } }" },
              { "query": "{ hero(episode: EMPIRE) { name } }" }
            ]
            """);

        // assert
        var diagnosticError = Assert.Single(listener.Errors);
        Assert.Equal(
            "Request batching is disabled. Enable it with GraphQLServerOptions.Batching.",
            diagnosticError.Message);
        Assert.NotNull(result.Errors);
        var responseError = Assert.Single(result.Errors);
        Assert.Equal("Invalid GraphQL Request.", responseError["message"]);
    }

    [Fact]
    public async Task RequestBatch_Should_WriteRequestIndex_When_ItemFailsValidation()
    {
        // arrange
        var server = CreateStarWarsServer();
        var client = server.CreateClient();

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url)
        {
            Content = new StringContent(
                """
                [
                  { "query": "{ hero(episode: EMPIRE) { name } }" },
                  { "query": "{ unknownField }" }
                ]
                """,
                Encoding.UTF8,
                "application/json")
        };
        request.Headers.Add("Accept", "application/jsonl");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // assert
        body
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line))
            .OrderBy(
                result => result.TryGetProperty("requestIndex", out var index)
                    ? index.GetInt32()
                    : -1)
            .Select(result => (object?)result)
            .MatchInlineSnapshots(
            [
                """
                {
                  "requestIndex": 0,
                  "data": {
                    "hero": {
                      "name": "Luke Skywalker"
                    }
                  }
                }
                """,
                """
                {
                  "requestIndex": 1,
                  "errors": [
                    {
                      "message": "The field 'unknownField' does not exist on the type 'Query'.",
                      "locations": [
                        {
                          "line": 1,
                          "column": 3
                        }
                      ],
                      "extensions": {
                        "type": "Query",
                        "field": "unknownField",
                        "responseName": "unknownField",
                        "specifiedBy": "https://spec.graphql.org/September2025/#sec-Field-Selections"
                      }
                    }
                  ]
                }
                """
            ]);
    }

    [Fact]
    public async Task RequestBatch_Should_RefuseEntry_When_VariableBatchExceedsMaxBatchSize()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .ModifyServerOptions(o => o.MaxBatchSize = 2));
        var client = server.CreateClient();

        // act
        using var request = CreatePostRequest(
            s_url,
            """
            [
              { "query": "{ hero(episode: NEW_HOPE) { name } }" },
              {
                "query": "query($episode: Episode!) { hero(episode: $episode) { name } }",
                "variables": [
                  { "episode": "NEW_HOPE" },
                  { "episode": "EMPIRE" },
                  { "episode": "JEDI" }
                ]
              }
            ]
            """,
            "application/graphql-response+json, application/jsonl");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                """
                Headers:
                Vary: Accept
                Content-Type: application/graphql-response+json; charset=utf-8
                Content-Length: 117
                -------------------------->
                Status Code: BadRequest
                -------------------------->
                {"errors":[{"message":"The batch size exceeds the maximum allowed batch size of 2.","extensions":{"code":"HC0009"}}]}
                """);
    }

    [Fact]
    public async Task RequestBatch_Should_RefuseEntry_When_VariableBatchingIsDisabled()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .ModifyServerOptions(o => o.Batching = AllowedBatching.RequestBatching));
        var client = server.CreateClient();

        // act
        using var request = CreatePostRequest(
            s_url,
            """
            [
              { "query": "{ hero(episode: NEW_HOPE) { name } }" },
              {
                "query": "query($episode: Episode!) { hero(episode: $episode) { name } }",
                "variables": [{ "episode": "NEW_HOPE" }, { "episode": "EMPIRE" }]
              }
            ]
            """,
            "application/graphql-response+json, application/jsonl");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                """
                Headers:
                Vary: Accept
                Content-Type: application/graphql-response+json; charset=utf-8
                Content-Length: 82
                -------------------------->
                Status Code: BadRequest
                -------------------------->
                {"errors":[{"message":"Invalid GraphQL Request.","extensions":{"code":"HC0009"}}]}
                """);
    }

    [Fact]
    public async Task RequestBatch_Should_ReportReasonToDiagnostics_When_VariableBatchingIsOff()
    {
        // arrange
        var listener = new RecordingListener();
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .AddDiagnosticEventListener(_ => listener)
                .ModifyServerOptions(o => o.Batching = AllowedBatching.RequestBatching));
        var client = server.CreateClient();

        // act
        using var request = CreatePostRequest(
            s_url,
            """
            [
              { "query": "{ hero(episode: NEW_HOPE) { name } }" },
              {
                "query": "query($episode: Episode!) { hero(episode: $episode) { name } }",
                "variables": [{ "episode": "NEW_HOPE" }, { "episode": "EMPIRE" }]
              }
            ]
            """,
            "application/graphql-response+json, application/jsonl");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Collection(
            listener.Errors,
            error => Assert.Equal(
                "Variable batching is disabled. Enable it with GraphQLServerOptions.Batching.",
                error.Message),
            error => Assert.Equal("Invalid GraphQL Request.", error.Message));
    }

    [Fact]
    public async Task OperationBatch_Should_ReportReasonToDiagnostics_When_BatchingIsDisabled()
    {
        // arrange
        var listener = new RecordingListener();
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .AddDiagnosticEventListener(_ => listener)
                .ModifyServerOptions(o => o.Batching = AllowedBatching.None));

        // act
        var result = await server.PostAsync(
            """
            {
              "query": "query a { __typename } query b { __typename }"
            }
            """,
            "/graphql?batchOperations=[a,b]");

        // assert
        var diagnosticError = Assert.Single(listener.Errors);
        Assert.Equal(
            "Request batching is disabled. Enable it with GraphQLServerOptions.Batching.",
            diagnosticError.Message);
        Assert.NotNull(result.Errors);
        var responseError = Assert.Single(result.Errors);
        Assert.Equal("Invalid GraphQL Request.", responseError["message"]);
    }

    [Fact]
    public async Task OperationBatch_Should_ExecuteEachOperation_When_BatchingIsEnabled()
    {
        // arrange
        var server = CreateStarWarsServer();

        // act
        var results = await server.PostOperationAsync(
            new ClientQueryRequest
            {
                Query =
                    """
                    query a { hero(episode: NEW_HOPE) { name } }
                    query b { hero(episode: EMPIRE) { name } }
                    """
            },
            "a,b");

        // assert
        results.MatchSnapshot();
    }

    [Fact]
    public async Task OperationBatch_Should_ReportGenericError_When_OperationNamesAreInvalid()
    {
        // arrange
        var listener = new RecordingListener();
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .AddDiagnosticEventListener(_ => listener));

        // act
        var result = await server.PostAsync(
            """
            {
              "query": "query a { __typename } query b { __typename }"
            }
            """,
            "/graphql?batchOperations=");

        // assert
        var diagnosticError = Assert.Single(listener.Errors);
        Assert.Equal("Invalid GraphQL Request.", diagnosticError.Message);
        Assert.NotNull(result.Errors);
        var responseError = Assert.Single(result.Errors);
        Assert.Equal("Invalid GraphQL Request.", responseError["message"]);
    }

    [Fact]
    public async Task OperationBatch_Should_Refuse_When_OperationCountExceedsMaxBatchSize()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .ModifyServerOptions(o => o.MaxBatchSize = 1));
        var client = server.CreateClient();
        const string document =
            """
            query a { hero(episode: NEW_HOPE) { name } }
            query b { hero(episode: EMPIRE) { name } }
            """;

        // act
        using var request = CreatePostRequest(
            new Uri("http://localhost:5000/graphql?batchOperations=[a,b]"),
            $$"""{ "query": {{JsonSerializer.Serialize(document)}} }""",
            "application/graphql-response+json, application/jsonl");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                """
                Headers:
                Vary: Accept
                Content-Type: application/graphql-response+json; charset=utf-8
                Content-Length: 117
                -------------------------->
                Status Code: BadRequest
                -------------------------->
                {"errors":[{"message":"The batch size exceeds the maximum allowed batch size of 1.","extensions":{"code":"HC0009"}}]}
                """);
    }

    [Fact]
    public async Task OperationBatch_Should_Refuse_When_VariableBatchExceedsMaxBatchSize()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .ModifyServerOptions(o => o.MaxBatchSize = 2));
        var client = server.CreateClient();
        const string document =
            """
            query a($episode: Episode!) { hero(episode: $episode) { name } }
            query b($episode: Episode!) { hero(episode: $episode) { id } }
            """;

        // act
        using var request = CreatePostRequest(
            new Uri("http://localhost:5000/graphql?batchOperations=[a,b]"),
            $$"""
            {
              "query": {{JsonSerializer.Serialize(document)}},
              "variables": [
                { "episode": "NEW_HOPE" },
                { "episode": "EMPIRE" },
                { "episode": "JEDI" }
              ]
            }
            """,
            "application/graphql-response+json, application/jsonl");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                """
                Headers:
                Vary: Accept
                Content-Type: application/graphql-response+json; charset=utf-8
                Content-Length: 117
                -------------------------->
                Status Code: BadRequest
                -------------------------->
                {"errors":[{"message":"The batch size exceeds the maximum allowed batch size of 2.","extensions":{"code":"HC0009"}}]}
                """);
    }

    [Fact]
    public async Task OperationBatch_Should_Refuse_When_VariableBatchingIsDisabled()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .ModifyServerOptions(o => o.Batching = AllowedBatching.RequestBatching));
        var client = server.CreateClient();
        const string document =
            """
            query a($episode: Episode!) { hero(episode: $episode) { name } }
            query b($episode: Episode!) { hero(episode: $episode) { id } }
            """;

        // act
        using var request = CreatePostRequest(
            new Uri("http://localhost:5000/graphql?batchOperations=[a,b]"),
            $$"""
            {
              "query": {{JsonSerializer.Serialize(document)}},
              "variables": [{ "episode": "NEW_HOPE" }, { "episode": "EMPIRE" }]
            }
            """,
            "application/graphql-response+json, application/jsonl");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                """
                Headers:
                Vary: Accept
                Content-Type: application/graphql-response+json; charset=utf-8
                Content-Length: 82
                -------------------------->
                Status Code: BadRequest
                -------------------------->
                {"errors":[{"message":"Invalid GraphQL Request.","extensions":{"code":"HC0009"}}]}
                """);
    }

    [Fact]
    public async Task OperationBatch_Should_ReportReasonToDiagnostics_When_VariableBatchingIsOff()
    {
        // arrange
        var listener = new RecordingListener();
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .AddDiagnosticEventListener(_ => listener)
                .ModifyServerOptions(o => o.Batching = AllowedBatching.RequestBatching));
        var client = server.CreateClient();
        const string document =
            """
            query a($episode: Episode!) { hero(episode: $episode) { name } }
            query b($episode: Episode!) { hero(episode: $episode) { id } }
            """;

        // act
        using var request = CreatePostRequest(
            new Uri("http://localhost:5000/graphql?batchOperations=[a,b]"),
            $$"""
            {
              "query": {{JsonSerializer.Serialize(document)}},
              "variables": [{ "episode": "NEW_HOPE" }, { "episode": "EMPIRE" }]
            }
            """,
            "application/graphql-response+json, application/jsonl");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Collection(
            listener.Errors,
            error => Assert.Equal(
                "Variable batching is disabled. Enable it with GraphQLServerOptions.Batching.",
                error.Message),
            error => Assert.Equal("Invalid GraphQL Request.", error.Message));
    }

    [Fact]
    public async Task Post_Should_RefuseQuery_When_QueriesOverPostAreOff()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureConventions: b => b.WithOptions(o => o.EnableQueriesOverPost = false));
        var client = server.CreateClient();

        // act
        using var request = CreatePostRequest(
            s_url,
            """{ "query": "{ __typename }" }""",
            "application/graphql-response+json");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Equal(
            """{"errors":[{"message":"The specified operation kind is not allowed."}]}""",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Post_Should_ExecuteMutation_When_QueriesOverPostAreOff()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureConventions: b => b.WithOptions(o => o.EnableQueriesOverPost = false));
        var client = server.CreateClient();

        // act
        using var request = CreatePostRequest(
            s_url,
            $$"""{ "query": {{JsonSerializer.Serialize(CreateReviewMutation)}} }""",
            "application/graphql-response+json");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            """{"data":{"createReview":{"stars":5}}}""",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task VariableBatch_Should_BeRefused_When_QueriesOverPostAreOff()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureConventions: b => b.WithOptions(o => o.EnableQueriesOverPost = false));
        var client = server.CreateClient();

        // act
        using var request = CreatePostRequest(
            s_url,
            """
            {
              "query": "query($episode: Episode!) { hero(episode: $episode) { name } }",
              "variables": [{ "episode": "NEW_HOPE" }, { "episode": "EMPIRE" }]
            }
            """,
            "application/graphql-response+json");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Equal(
            """{"errors":[{"message":"The specified operation kind is not allowed."}]}""",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(["GET", "HEAD"], response.Content.Headers.Allow);
    }

    [Fact]
    public async Task RequestBatch_Should_RefuseQueries_When_QueriesOverPostAreOff()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureConventions: b => b.WithOptions(o => o.EnableQueriesOverPost = false));
        var client = server.CreateClient();

        // act
        using var request = CreatePostRequest(
            s_url,
            $$"""
            [
              { "query": "{ hero(episode: EMPIRE) { name } }" },
              { "query": {{JsonSerializer.Serialize(CreateReviewMutation)}} }
            ]
            """,
            "application/jsonl");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // assert
        body
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line))
            .OrderBy(
                result => result.TryGetProperty("requestIndex", out var index)
                    ? index.GetInt32()
                    : -1)
            .Select(result => (object?)result)
            .MatchInlineSnapshots(
            [
                """
                {
                  "requestIndex": 0,
                  "errors": [
                    {
                      "message": "The specified operation kind is not allowed."
                    }
                  ]
                }
                """,
                """
                {
                  "requestIndex": 1,
                  "data": {
                    "createReview": {
                      "stars": 5
                    }
                  }
                }
                """
            ]);
    }

    [Fact]
    public async Task OperationBatch_Should_RefuseQueries_When_QueriesOverPostAreOff()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureConventions: b => b.WithOptions(o => o.EnableQueriesOverPost = false));
        var client = server.CreateClient();
        const string document =
            """
            query a { hero(episode: NEW_HOPE) { name } }
            mutation b { createReview(episode: NEW_HOPE, review: { stars: 5 }) { stars } }
            """;

        // act
        using var request = CreatePostRequest(
            new Uri("http://localhost:5000/graphql?batchOperations=[a,b]"),
            $$"""{ "query": {{JsonSerializer.Serialize(document)}} }""",
            "application/jsonl");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // assert
        body
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line))
            .OrderBy(
                result => result.TryGetProperty("requestIndex", out var index)
                    ? index.GetInt32()
                    : -1)
            .Select(result => (object?)result)
            .MatchInlineSnapshots(
            [
                """
                {
                  "requestIndex": 0,
                  "errors": [
                    {
                      "message": "The specified operation kind is not allowed."
                    }
                  ]
                }
                """,
                """
                {
                  "requestIndex": 1,
                  "data": {
                    "createReview": {
                      "stars": 5
                    }
                  }
                }
                """
            ]);
    }

    [Fact]
    public async Task Post_Should_StreamSubscription_When_QueriesOverPostAreOff()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureConventions: b => b.WithOptions(o => o.EnableQueriesOverPost = false));
        var client = server.CreateClient();

        // act
        using var request = CreatePostRequest(
            s_url,
            """{ "query": "subscription { onReview(episode: NEW_HOPE) { stars } }" }""",
            "text/event-stream");
        using var response = await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Post_Should_ExecuteQuery_When_InterceptorAllowsQueries()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .AddHttpRequestInterceptor<AllowAllRequestInterceptor>(),
            configureConventions: b => b.WithOptions(o => o.EnableQueriesOverPost = false));
        var client = server.CreateClient();

        // act
        using var request = CreatePostRequest(
            s_url,
            """{ "query": "{ __typename }" }""",
            "application/graphql-response+json");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            """{"data":{"__typename":"Query"}}""",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private static HttpRequestMessage CreatePostRequest(Uri url, string body, string acceptHeader)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Accept", acceptHeader);

        return request;
    }

    public sealed class AllowAllRequestInterceptor : DefaultHttpRequestInterceptor
    {
        public override async ValueTask OnCreateAsync(
            HttpContext context,
            IRequestExecutor requestExecutor,
            OperationRequestBuilder requestBuilder,
            CancellationToken cancellationToken)
        {
            await base.OnCreateAsync(context, requestExecutor, requestBuilder, cancellationToken);
            requestBuilder.SetFlags(RequestFlags.AllowAll);
        }
    }

    public class ErrorRequestInterceptor : DefaultHttpRequestInterceptor
    {
        public override ValueTask OnCreateAsync(
            HttpContext context,
            IRequestExecutor requestExecutor,
            OperationRequestBuilder requestBuilder,
            CancellationToken cancellationToken)
        {
            throw new GraphQLException("MyCustomError");
        }
    }

    public class TestListener : ServerDiagnosticEventListener
    {
        public bool Triggered { get; set; }

        public override IDisposable ExecuteHttpRequest(HttpContext context, HttpRequestKind kind)
        {
            Triggered = true;
            return EmptyScope;
        }
    }

    public class NullListQuery
    {
        public List<string?> NullValues => [null, "abc", null];
    }

    public sealed class RecordingListener : ServerDiagnosticEventListener
    {
        public List<IError> Errors { get; } = [];

        public override void HttpRequestError(HttpContext context, IError error)
            => Errors.Add(error);
    }
}
