using System.Net;
#if !NET11_0_OR_GREATER
using System.Net.Http.Json;
#endif
using System.Text;
using System.Text.Json;
using HotChocolate.AspNetCore.Formatters;
using HotChocolate.AspNetCore.Tests.Utilities;
using HotChocolate.Features;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using static System.Net.Http.HttpCompletionOption;
using static System.Net.HttpStatusCode;
using static HotChocolate.AspNetCore.HttpTransportVersion;
using MediaTypeHeaderValue = System.Net.Http.Headers.MediaTypeHeaderValue;
using OperationInfo = HotChocolate.Execution.Pipeline.OperationInfo;
using WellKnownRequestMiddleware = HotChocolate.Execution.WellKnownRequestMiddleware;

namespace HotChocolate.AspNetCore;

public sealed class GraphQLOverHttpSpecTests(TestServerFactory serverFactory)
    : ServerTestBase(serverFactory)
{
    private static readonly Uri s_url = new("http://localhost:5000/graphql");
    private static readonly HttpMethod s_queryMethod = new("QUERY");
    private static readonly string s_oversizedRequest =
        $$"""
        {
            "query": "{ __typename }",
            "extensions": { "padding": "{{new string('a', MaxAllowedRequestSize)}}" }
        }
        """;

    private const int MaxAllowedRequestSize = 256;
    private const string NotWellFormedRequest = """{ "query": 123 }""";
    private const string EmptyBatchRequest = "[]";
    private const string NonObjectBatchRequest = "[1]";
    private const string AmbiguousOperationRequest =
        """{ "query": "query A { __typename } query B { __typename }" }""";
    private const string VariablesNotJsonQuery = "?query=%7B%20__typename%20%7D&variables=%7B";
    private const string ExtensionsNotJsonQuery = "?query=%7B%20__typename%20%7D&extensions=%7B";
    private const string ExtensionsOnlyNotJsonQuery = "?extensions=%7B";
    private const string GraphQLResponseAndEventStream =
        "application/graphql-response+json, text/event-stream";
    private const string BrowserAccept =
        "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8";
    private const string LowHtmlAccept = "application/graphql-response+json, text/html;q=0.1";
    private const string SpecAccept = "application/graphql-response+json, application/json;q=0.9";
    private const string InvalidVariableRequest =
        """
        {
            "query": "query($e: Episode!) { hero(episode: $e) { name } }",
            "variables": { "e": "UNKNOWN" }
        }
        """;

    [Theory]
    [InlineData(null, Latest, ContentType.GraphQLResponse)]
    [InlineData(null, Legacy, ContentType.Json)]
    [InlineData(null, September2026, ContentType.GraphQLResponse)]
    [InlineData("*/*", Latest, ContentType.GraphQLResponse)]
    [InlineData("*/*", Legacy, ContentType.Json)]
    [InlineData("application/*", Latest, ContentType.GraphQLResponse)]
    [InlineData("application/*", Legacy, ContentType.Json)]
    [InlineData("application/json, */*", Latest, ContentType.GraphQLResponse)]
    [InlineData("application/json, */*", Legacy, ContentType.Json)]
    [InlineData("application/json, application/*", Latest, ContentType.GraphQLResponse)]
    [InlineData("application/json, application/*", Legacy, ContentType.Json)]
    [InlineData("application/json, text/plain, */*", Latest, ContentType.GraphQLResponse)]
    [InlineData("application/json, text/plain, */*", Legacy, ContentType.Json)]
    [InlineData(ContentType.Json, Latest, ContentType.Json)]
    [InlineData(ContentType.Json, Legacy, ContentType.Json)]
    [InlineData(ContentType.Json, September2026, ContentType.Json)]
    [InlineData(ContentType.GraphQLResponse, Latest, ContentType.GraphQLResponse)]
    [InlineData(ContentType.GraphQLResponse, Legacy, ContentType.GraphQLResponse)]
    [InlineData("application/graphql-response+json; charset=utf-8, multipart/mixed; charset=utf-8",
            Latest, ContentType.GraphQLResponse)]
    [InlineData("application/graphql-response+json; charset=utf-8, multipart/mixed; charset=utf-8",
            Legacy, ContentType.GraphQLResponse)]
    [InlineData("application/graphql-response+json, multipart/mixed", Latest, ContentType.GraphQLResponse)]
    [InlineData("application/graphql-response+json, multipart/mixed", Legacy, ContentType.GraphQLResponse)]
    [InlineData("multipart/mixed,application/graphql-response+json", Latest, ContentType.GraphQLResponse)]
    [InlineData("multipart/mixed,application/graphql-response+json", Legacy, ContentType.GraphQLResponse)]
    [InlineData("text/event-stream, multipart/mixed,application/json, application/graphql-response+json",
            Latest, ContentType.GraphQLResponse)]
    [InlineData("text/event-stream, multipart/mixed,application/json, application/graphql-response+json",
            Legacy, ContentType.GraphQLResponse)]
    [InlineData("application/graphql-response+json; charset=utf-8, application/json; charset=utf-8",
            Latest, ContentType.GraphQLResponse)]
    [InlineData("application/graphql-response+json; charset=utf-8, application/json; charset=utf-8",
            Legacy, ContentType.GraphQLResponse)]
    public async Task SingleResult_Success(string? acceptHeader, HttpTransportVersion transportVersion,
        string expectedContentType)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                $$$"""
                Headers:
                Vary: Accept
                Content-Type: {{{expectedContentType}}}
                Content-Length: 31
                -------------------------->
                Status Code: OK
                -------------------------->
                {"data":{"__typename":"Query"}}
                """);
    }

    [Theory]
    [InlineData("multipart/mixed")]
    [InlineData("multipart/*")]
    public async Task SingleResult_MultipartAcceptHeader(string acceptHeader)
    {
        // arrange
        var server = CreateStarWarsServer();
        var client = server.CreateClient();

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });
        request.Headers.Add("Accept", acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                """
                Headers:
                Vary: Accept
                Content-Type: multipart/mixed; boundary="-"
                -------------------------->
                Status Code: OK
                -------------------------->

                ---
                Content-Type: application/json; charset=utf-8

                {"data":{"__typename":"Query"}}
                -----

                """);
    }

    [Theory]
    [InlineData("text/event-stream")]
    [InlineData("text/*")]
    public async Task SingleResult_Should_WriteOneNextEvent_When_EventStreamIsAccepted(
        string acceptHeader)
    {
        // arrange
        var server = CreateStarWarsServer();
        var client = server.CreateClient();

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });
        request.Headers.Add("Accept", acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                """
                Headers:
                Vary: Accept
                Content-Type: text/event-stream; charset=utf-8
                -------------------------->
                Status Code: OK
                -------------------------->
                event: next
                data: {"data":{"__typename":"Query"}}

                event: complete
                data:


                """);
    }

    [Theory]
    [InlineData(null, Latest, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(null, Legacy, OK, ContentType.Json)]
    [InlineData(null, September2026, BadRequest, ContentType.GraphQLResponse)]
    [InlineData("*/*", Latest, BadRequest, ContentType.GraphQLResponse)]
    [InlineData("*/*", Legacy, OK, ContentType.Json)]
    [InlineData("application/*", Latest, BadRequest, ContentType.GraphQLResponse)]
    [InlineData("application/*", Legacy, OK, ContentType.Json)]
    [InlineData(ContentType.Json, Latest, BadRequest, ContentType.Json)]
    [InlineData(ContentType.Json, Legacy, OK, ContentType.Json)]
    [InlineData(ContentType.Json, September2026, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(ContentType.GraphQLResponse, Latest, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(ContentType.GraphQLResponse, Legacy, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(ContentType.GraphQLResponse, September2026, BadRequest, ContentType.GraphQLResponse)]
    public async Task Query_No_Body(string? acceptHeader, HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode, string expectedContentType)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = new ByteArrayContent([])
        {
            Headers =
            {
                ContentType = new MediaTypeHeaderValue("application/json")
                {
                    CharSet = "utf-8"
                }
            }
        };
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                $$$"""
                Headers:
                Vary: Accept
                Content-Type: {{{expectedContentType}}}
                Content-Length: 80
                -------------------------->
                Status Code: {{{expectedStatusCode}}}
                -------------------------->
                {"errors":[{"message":"Invalid JSON document.","extensions":{"code":"HC0012"}}]}
                """);
    }

    [Theory]
    [InlineData(null, Latest, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(null, Legacy, OK, ContentType.Json)]
    [InlineData(null, September2026, BadRequest, ContentType.GraphQLResponse)]
    [InlineData("*/*", Latest, BadRequest, ContentType.GraphQLResponse)]
    [InlineData("*/*", Legacy, OK, ContentType.Json)]
    [InlineData("application/*", Latest, BadRequest, ContentType.GraphQLResponse)]
    [InlineData("application/*", Legacy, OK, ContentType.Json)]
    [InlineData(ContentType.Json, Latest, OK, ContentType.Json)]
    [InlineData(ContentType.Json, Legacy, OK, ContentType.Json)]
    [InlineData(ContentType.Json, September2026, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(ContentType.GraphQLResponse, Latest, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(ContentType.GraphQLResponse, Legacy, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(ContentType.GraphQLResponse, September2026, BadRequest, ContentType.GraphQLResponse)]
    public async Task ValidationError(string? acceptHeader, HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode, string expectedContentType)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typ$ename }" });
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                $"""
                Headers:
                Vary: Accept
                Content-Type: {expectedContentType}
                Content-Length: 146
                -------------------------->
                Status Code: {expectedStatusCode}
                -------------------------->

                """
                + """{"errors":[{"message":"Expected a `Name`-token, but found a """
                + """`Dollar`-token.","locations":[{"line":1,"column":8}],"extensions":"""
                + """{"code":"HC0011"}}]}""");
    }

    [Theory]
    [InlineData(null, Latest, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(null, Legacy, OK, ContentType.Json)]
    [InlineData(null, September2026, UnprocessableContent, ContentType.GraphQLResponse)]
    [InlineData("*/*", Latest, BadRequest, ContentType.GraphQLResponse)]
    [InlineData("*/*", Legacy, OK, ContentType.Json)]
    [InlineData("application/*", Latest, BadRequest, ContentType.GraphQLResponse)]
    [InlineData("application/*", Legacy, OK, ContentType.Json)]
    [InlineData(ContentType.Json, Latest, OK, ContentType.Json)]
    [InlineData(ContentType.Json, Legacy, OK, ContentType.Json)]
    [InlineData(ContentType.Json, September2026, UnprocessableContent, ContentType.GraphQLResponse)]
    [InlineData(ContentType.GraphQLResponse, Latest, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(ContentType.GraphQLResponse, Legacy, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(ContentType.GraphQLResponse, September2026, UnprocessableContent,
            ContentType.GraphQLResponse)]
    public async Task ValidationError2(string? acceptHeader, HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode, string expectedContentType)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __type name }" });
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            expectedContentType,
            response.Content.Headers.GetValues("Content-Type").Single());
        Assert.Equal(expectedStatusCode, response.StatusCode);
    }

    [Fact]
    public async Task UnsupportedAcceptHeaderValue()
    {
        // arrange
        var server = CreateStarWarsServer();
        var client = server.CreateClient();

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });
        request.Headers.TryAddWithoutValidation("Accept", "unsupported");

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
                Content-Length: 140
                -------------------------->
                Status Code: BadRequest
                -------------------------->
                {"errors":[{"message":"Unable to parse the accept header value `unsupported`.","extensions":{"code":"HC0064","headerValue":"unsupported"}}]}
                """);
    }

    [Fact]
    public async Task UnsupportedApplicationAcceptHeaderValue()
    {
        // arrange
        var server = CreateStarWarsServer();
        var client = server.CreateClient();

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });

        request.Headers.TryAddWithoutValidation("Accept", "application/unsupported");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                """
                Headers:
                Vary: Accept
                -------------------------->
                Status Code: NotAcceptable
                -------------------------->

                """);
    }

    [Fact]
    public async Task EventStream_Sends_KeepAlive()
    {
        // arrange
        var server = CreateStarWarsServer();
        var client = server.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(30);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(
            new ClientQueryRequest
            {
                Query = "subscription {delay(count: 2, delay:15000)}"
            });
        request.Headers.Add("Accept", "text/event-stream");

        using var response = await client.SendAsync(
            request,
            ResponseHeadersRead,
            TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                """
                Headers:
                Vary: Accept
                Cache-Control: no-cache
                Content-Type: text/event-stream; charset=utf-8
                -------------------------->
                Status Code: OK
                -------------------------->
                event: next
                data: {"data":{"delay":"next"}}

                :

                event: next
                data: {"data":{"delay":"next"}}

                :

                event: complete
                data:


                """);
    }

    [Fact]
    public async Task EventStream_When_Accept_Is_All()
    {
        // arrange
        var server = CreateStarWarsServer();
        var client = server.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(60);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(
            new ClientQueryRequest
            {
                Query = "subscription {delay(count: 2, delay:15000)}"
            });
        request.Headers.Add("Accept", "*/*");

        using var httpResponse = await client.SendAsync(
            request,
            ResponseHeadersRead,
            TestContext.Current.CancellationToken);
        using var response = new GraphQLHttpResponse(httpResponse);

        // assert
        Assert.Equal(OK, response.StatusCode);
        Assert.Equal("text/event-stream", httpResponse.Content.Headers.ContentType?.MediaType);

        var results = new List<string>();

        await foreach (var result in response.ReadAsResultStreamAsync())
        {
            results.Add(result.Data.ToString());
        }

        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal("{\"delay\":\"next\"}", r));
    }

    [Fact]
    public async Task EventStream_When_Accept_Is_All_And_Subscription_Directive()
    {
        // arrange
        var server = CreateStarWarsServer();
        var client = server.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(60);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(
            new ClientQueryRequest
            {
                Query = "subscription foo @foo(bar: 1) {delay(count: 2, delay:15000)}"
            });
        request.Headers.Add("Accept", "*/*");

        using var httpResponse = await client.SendAsync(
            request,
            ResponseHeadersRead,
            TestContext.Current.CancellationToken);
        using var response = new GraphQLHttpResponse(httpResponse);

        // assert
        Assert.Equal(OK, response.StatusCode);
        Assert.Equal("text/event-stream", httpResponse.Content.Headers.ContentType?.MediaType);

        var results = new List<string>();

        await foreach (var result in response.ReadAsResultStreamAsync())
        {
            results.Add(result.Data.ToString());
        }

        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal("{\"delay\":\"next\"}", r));
    }

    [Fact]
    public async Task OperationBatch()
    {
        // arrange
        var server = CreateStarWarsServer();
        var client = new DefaultGraphQLHttpClient(server.CreateClient());
        var snapshot = new Snapshot();

        // act
        var request = new GraphQLHttpRequest(
            new OperationBatchRequest(
            [
                new OperationRequest(
                    """
                    {
                        hero(episode: NEW_HOPE) {
                            name
                        }
                    }
                    """),
                new OperationRequest(
                    """
                    {
                        hero(episode: EMPIRE) {
                            name
                        }
                    }
                    """)
            ]),
            new Uri("http://localhost:5000/graphql"));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(OK, response.StatusCode);

        var sortedResults = new SortedList<(int?, int?), OperationResult>();

        await foreach (var result in response.ReadAsResultStreamAsync())
        {
            sortedResults.Add((result.RequestIndex, result.VariableIndex), result);
        }

        foreach (var result in sortedResults.Values)
        {
            snapshot.Add(result);
        }

        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task VariableBatch()
    {
        // arrange
        var server = CreateStarWarsServer();
        var client = new DefaultGraphQLHttpClient(server.CreateClient());
        var snapshot = new Snapshot();

        // act
        var request = new GraphQLHttpRequest(
            new VariableBatchRequest(
                """
                query($episode: Episode!) {
                    hero(episode: $episode) {
                        name
                    }
                }
                """,
                variables:
                [
                    new Dictionary<string, object?> { { "episode", "NEW_HOPE" } },
                    new Dictionary<string, object?> { { "episode", "EMPIRE" } }
                ]),
            new Uri("http://localhost:5000/graphql"));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(OK, response.StatusCode);

        await foreach (var result in response.ReadAsResultStreamAsync())
        {
            snapshot.Add(result);
        }

        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task After_Execution_StatusCode_Is_200()
    {
        // arrange
        var server = CreateStarWarsServer();
        var client = new DefaultGraphQLHttpClient(server.CreateClient());

        // act
        var request = new GraphQLHttpRequest(
            new OperationRequest("{ error }"),
            new Uri("http://localhost:5000/notnull"));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(OK, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_OnError_Value_Returns_BadRequest()
    {
        // arrange
        var client = GetClient(Latest);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = new StringContent(
            """{"query":"{ __typename }","onError":"HALT"}""",
            Encoding.UTF8,
            "application/json");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("onError", body, StringComparison.OrdinalIgnoreCase);
    }

    // From the September 2026 edition on, a result that carries both data and errors is answered
    // 294, and as a 2xx it keeps application/json for a client that asked for that media type.
    [Theory]
    [InlineData(null, Draft20250508, OK, ContentType.GraphQLResponse)]
    [InlineData(null, September2026, (HttpStatusCode)294, ContentType.GraphQLResponse)]
    [InlineData(ContentType.Json, September2026, (HttpStatusCode)294, ContentType.Json)]
    public async Task Post_Should_ReturnPartialSuccess_When_ResultHasDataAndErrors(
        string? acceptHeader,
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        string expectedContentType)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(
            new ClientQueryRequest
            {
                Query = """{ character(characterIds: ["1000", "unknown"]) { name } }"""
            });
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                $$$"""
                Headers:
                Vary: Accept
                Content-Type: {{{expectedContentType}}}
                Content-Length: 156
                -------------------------->
                Status Code: {{{expectedStatusCode}}}
                -------------------------->
                {"errors":[{"message":"Could not resolve a character for the character-id unknown.","path":["character"]}],"data":{"character":[{"name":"Luke Skywalker"}]}}
                """);
    }

    // A non-null violation at the root erases data to null, which is still a data entry, so
    // the result is a partial success rather than a request error.
    [Theory]
    [InlineData(Draft20250508, OK)]
    [InlineData(September2026, (HttpStatusCode)294)]
    public async Task Post_Should_ReturnPartialSuccess_When_NonNullViolationErasesData(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s.AddGraphQLServer("notnull").AddHttpResponseFormatter(
                new HttpResponseFormatterOptions
                {
                    HttpTransportVersion = transportVersion
                }));
        var client = server.CreateClient();

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri("http://localhost:5000/notnull"));
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ error }" });

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                $$$"""
                Headers:
                Vary: Accept
                Content-Type: application/graphql-response+json; charset=utf-8
                Content-Length: 129
                -------------------------->
                Status Code: {{{expectedStatusCode}}}
                -------------------------->
                {"errors":[{"message":"Cannot return null for non-nullable field.","path":["error"],"extensions":{"code":"HC0018"}}],"data":null}
                """);
    }

    // From the September 2026 edition on, a request the server read but cannot execute is answered
    // 422: one that is not a well-formed GraphQL-over-HTTP request, one whose operation cannot
    // be determined, and one whose variables cannot be coerced.
    [Theory]
    [InlineData(NotWellFormedRequest, Draft20250508, BadRequest)]
    [InlineData(NotWellFormedRequest, September2026, UnprocessableContent)]
    [InlineData(EmptyBatchRequest, Draft20250508, BadRequest)]
    [InlineData(EmptyBatchRequest, September2026, UnprocessableContent)]
    [InlineData(NonObjectBatchRequest, Draft20250508, BadRequest)]
    [InlineData(NonObjectBatchRequest, September2026, UnprocessableContent)]
    [InlineData(AmbiguousOperationRequest, Draft20250508, BadRequest)]
    [InlineData(AmbiguousOperationRequest, September2026, UnprocessableContent)]
    [InlineData(InvalidVariableRequest, Draft20250508, BadRequest)]
    [InlineData(InvalidVariableRequest, September2026, UnprocessableContent)]
    public async Task Post_Should_ReturnUnprocessableContent_When_RequestCannotBeExecuted(
        string body,
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(ContentType.GraphQLResponse, response.Content.Headers.ContentType?.ToString());
    }

    [Theory]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, UnprocessableContent)]
    public async Task Post_Should_ReturnUnprocessableContent_When_MultipartRequestIsNotWellFormed(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var form = new MultipartFormDataContent
        {
            { new StringContent(NotWellFormedRequest), "operations" },
            { new StringContent("{}"), "map" }
        };
        form.Headers.Add(HttpHeaderKeys.Preflight, "1");

        using var response = await client.PostAsync(
            s_url,
            form,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
    }

    // A document that cannot be parsed in a multipart request is answered on the same terms as
    // one in a JSON body.
    [Theory]
    [InlineData(Legacy, OK, ContentType.Json)]
    [InlineData(Draft20250508, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(September2026, BadRequest, ContentType.GraphQLResponse)]
    public async Task Post_Should_ApplyContentTypeRule_When_MultipartDocumentCannotBeParsed(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        string expectedContentType)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var form = new MultipartFormDataContent
        {
            { new StringContent("""{ "query": "{" }"""), "operations" },
            { new StringContent("{}"), "map" }
        };
        form.Headers.Add(HttpHeaderKeys.Preflight, "1");

        using var response = await client.PostAsync(
            s_url,
            form,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
    }

    // A persisted operation request whose document cannot be parsed is answered on the same
    // terms as a plain request.
    [Theory]
    [InlineData(null, Draft20250508, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(ContentType.Json, Draft20250508, OK, ContentType.Json)]
    [InlineData(ContentType.Json, September2026, BadRequest, ContentType.GraphQLResponse)]
    public async Task Post_Should_ApplyContentTypeRule_When_PersistedDocumentCannotBeParsed(
        string? acceptHeader,
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        string expectedContentType)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri("http://localhost:5000/graphql/persisted/abc"));
        request.Content = new StringContent(
            """{ "query": "{" }""",
            Encoding.UTF8,
            "application/json");
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
    }

    // From the September 2026 edition on, a request body over the maximum request size is answered
    // 413.
    [Theory]
    [InlineData(null, Legacy, OK, ContentType.Json)]
    [InlineData(null, Draft20250508, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(null, September2026, RequestEntityTooLarge, ContentType.GraphQLResponse)]
    [InlineData(ContentType.Json, Draft20250508, BadRequest, ContentType.Json)]
    [InlineData(
        ContentType.Json,
        September2026,
        RequestEntityTooLarge,
        ContentType.GraphQLResponse)]
    public async Task Post_Should_ReturnContentTooLarge_When_BodyExceedsMaxRequestSize(
        string? acceptHeader,
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        string expectedContentType)
    {
        // arrange
        var client = GetSizeLimitedClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = new StringContent(s_oversizedRequest, Encoding.UTF8, "application/json");
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        body.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Request size exceeds maximum allowed size.",
                  "extensions": {
                    "code": "HC0010"
                  }
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, RequestEntityTooLarge)]
    public async Task Post_Should_ReturnContentTooLarge_When_PersistedBodyExceedsMaxRequestSize(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetSizeLimitedClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri("http://localhost:5000/graphql/persisted/abc"));
        request.Content = new StringContent(s_oversizedRequest, Encoding.UTF8, "application/json");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(ContentType.GraphQLResponse, response.Content.Headers.ContentType?.ToString());
    }

    // From the September 2026 edition on, a request body over the web server's limit is answered
    // 413.
    [Theory]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, RequestEntityTooLarge)]
    public async Task Post_Should_ReturnContentTooLarge_When_BodyExceedsServerLimit(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetServerBodyLimitedClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = new StringContent(
            """{ "query": "{ __typename }" }""",
            Encoding.UTF8,
            "application/json");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(ContentType.GraphQLResponse, response.Content.Headers.ContentType?.ToString());
        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        body.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The request body exceeds the maximum size the server accepts.",
                  "extensions": {
                    "code": "HC0136"
                  }
                }
              ]
            }
            """);
    }

    // The maximum request size applies to the operations field of a multipart request.
    [Theory]
    [InlineData(Legacy, OK, ContentType.Json)]
    [InlineData(Draft20250508, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(September2026, RequestEntityTooLarge, ContentType.GraphQLResponse)]
    public async Task Post_Should_ReturnContentTooLarge_When_MultipartOperationsExceedsLimit(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        string expectedContentType)
    {
        // arrange
        var client = GetSizeLimitedClient(transportVersion);

        // act
        using var form = new MultipartFormDataContent
        {
            { new StringContent(s_oversizedRequest), "operations" },
            { new StringContent("{}"), "map" }
        };
        form.Headers.Add(HttpHeaderKeys.Preflight, "1");

        using var response = await client.PostAsync(
            s_url,
            form,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        body.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Request size exceeds maximum allowed size.",
                  "extensions": {
                    "code": "HC0010"
                  }
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, RequestEntityTooLarge)]
    public async Task Post_Should_ReturnContentTooLarge_When_MultipartFileExceedsSectionLimit(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetFormLimitedClient(
            transportVersion,
            o => o.MultipartBodyLengthLimit = 1024);

        // act
        using var form = new MultipartFormDataContent
        {
            { new StringContent("""{ "query": "{ __typename }" }"""), "operations" },
            { new StringContent("""{ "1": ["variables.file"] }"""), "map" },
            { new ByteArrayContent(new byte[2048]), "1", "file.bin" }
        };
        form.Headers.Add(HttpHeaderKeys.Preflight, "1");

        using var response = await client.PostAsync(
            s_url,
            form,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        body.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The multipart section '1' exceeds the maximum allowed size.",
                  "extensions": {
                    "code": "HC0135"
                  }
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, RequestEntityTooLarge)]
    public async Task Post_Should_ReturnContentTooLarge_When_MultipartMapExceedsSectionLimit(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetFormLimitedClient(
            transportVersion,
            o => o.MultipartBodyLengthLimit = 1024);

        // act
        using var form = new MultipartFormDataContent
        {
            { new StringContent("""{ "query": "{ __typename }" }"""), "operations" },
            { new StringContent("{}" + new string(' ', 2048)), "map" }
        };
        form.Headers.Add(HttpHeaderKeys.Preflight, "1");

        using var response = await client.PostAsync(
            s_url,
            form,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        body.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The multipart section 'map' exceeds the maximum allowed size.",
                  "extensions": {
                    "code": "HC0135"
                  }
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, RequestEntityTooLarge)]
    public async Task Post_Should_ReturnContentTooLarge_When_MultipartBodyExceedsBufferLimit(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetFormLimitedClient(
            transportVersion,
            o =>
            {
                o.BufferBody = true;
                o.BufferBodyLengthLimit = 1024;
            });

        // act
        using var form = new MultipartFormDataContent
        {
            { new StringContent("""{ "query": "{ __typename }" }"""), "operations" },
            { new StringContent("""{ "1": ["variables.file"] }"""), "map" },
            { new ByteArrayContent(new byte[2048]), "1", "file.bin" }
        };
        form.Headers.Add(HttpHeaderKeys.Preflight, "1");

        using var response = await client.PostAsync(
            s_url,
            form,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        body.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The request body exceeds the maximum size the server accepts.",
                  "extensions": {
                    "code": "HC0136"
                  }
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, RequestEntityTooLarge)]
    public async Task Post_Should_ReturnContentTooLarge_When_MultipartBodyExceedsServerLimit(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetServerBodyLimitedClient(transportVersion);

        // act
        using var form = new MultipartFormDataContent
        {
            { new StringContent("""{ "query": "{ __typename }" }"""), "operations" },
            { new StringContent("{}"), "map" }
        };
        form.Headers.Add(HttpHeaderKeys.Preflight, "1");

        using var response = await client.PostAsync(
            s_url,
            form,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        body.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The request body exceeds the maximum size the server accepts.",
                  "extensions": {
                    "code": "HC0136"
                  }
                }
              ]
            }
            """);
    }

    // A multipart limit on the form's structure is answered 400 under every revision.
    [Theory]
    [InlineData(Draft20250508)]
    [InlineData(September2026)]
    public async Task Post_Should_ReturnBadRequest_When_MultipartSectionCountExceedsLimit(
        HttpTransportVersion transportVersion)
    {
        // arrange
        var client = GetFormLimitedClient(transportVersion, o => o.ValueCountLimit = 1);

        // act
        using var form = new MultipartFormDataContent
        {
            { new StringContent("""{ "query": "{ __typename }" }"""), "operations" },
            { new StringContent("{}"), "map" }
        };
        form.Headers.Add(HttpHeaderKeys.Preflight, "1");

        using var response = await client.PostAsync(
            s_url,
            form,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(BadRequest, response.StatusCode);
        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        body.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The multipart form could not be read.",
                  "extensions": {
                    "code": "HC0033",
                    "underlyingError": "Form value count limit 1 exceeded."
                  }
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, UnprocessableContent)]
    public async Task Get_Should_ReturnUnprocessableContent_When_DocumentIdIsInvalid(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri($"{s_url}?id=not%20valid!!"));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
    }

    // A GET parameter that must be JSON but is not makes the request not well-formed, whether
    // or not a document accompanies it. A request body that is not JSON is unreadable and stays
    // 400.
    [Theory]
    [InlineData(VariablesNotJsonQuery, Draft20250508, BadRequest)]
    [InlineData(VariablesNotJsonQuery, September2026, UnprocessableContent)]
    [InlineData(ExtensionsNotJsonQuery, Draft20250508, BadRequest)]
    [InlineData(ExtensionsNotJsonQuery, September2026, UnprocessableContent)]
    [InlineData(ExtensionsOnlyNotJsonQuery, Draft20250508, BadRequest)]
    [InlineData(ExtensionsOnlyNotJsonQuery, September2026, UnprocessableContent)]
    public async Task Get_Should_ReturnUnprocessableContent_When_JsonParameterIsNotValidJson(
        string queryString,
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri($"{s_url}{queryString}"));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
    }

    [Theory]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, UnprocessableContent)]
    public async Task Get_Should_ReturnUnprocessableContent_When_RequestIsNotWellFormed(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"{s_url}?query="));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
    }

    // A document that cannot be parsed is answered on the same terms over GET as over POST:
    // 400 for application/graphql-response+json, 200 for application/json under Legacy and the
    // 2025-05-08 revision, and 400 for application/json from the September 2026 edition on.
    [Theory]
    [InlineData(null, Draft20250508, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(ContentType.Json, Legacy, OK, ContentType.Json)]
    [InlineData(ContentType.Json, Draft20250508, OK, ContentType.Json)]
    [InlineData(ContentType.Json, September2026, BadRequest, ContentType.GraphQLResponse)]
    public async Task Get_Should_ApplyContentTypeRule_When_DocumentCannotBeParsed(
        string? acceptHeader,
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        string expectedContentType)
    {
        // arrange
        var client = GetClient(transportVersion);
        var query = Uri.EscapeDataString("{ __typ$ename }");

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri($"{s_url}?query={query}"));
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
    }

    // A body without a JSON token is a body the server cannot read, so it stays 400.
    [Theory]
    [InlineData(Draft20250508)]
    [InlineData(September2026)]
    public async Task Post_Should_ReturnBadRequest_When_BodyHasNoJsonToken(
        HttpTransportVersion transportVersion)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = new StringContent("   ", Encoding.UTF8, "application/json");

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
                Content-Length: 80
                -------------------------->
                Status Code: BadRequest
                -------------------------->
                {"errors":[{"message":"Invalid JSON document.","extensions":{"code":"HC0012"}}]}
                """);
    }

    // A failure inside the server is answered 500 for application/graphql-response+json, and
    // for application/json from the September 2026 edition on. The legacy application/json path
    // keeps its 200.
    [Theory]
    [InlineData(Legacy, OK, ContentType.Json)]
    [InlineData(Draft20250508, InternalServerError, ContentType.GraphQLResponse)]
    [InlineData(September2026, InternalServerError, ContentType.GraphQLResponse)]
    public async Task Post_Should_ReturnInternalServerError_When_PipelineThrowsUnexpectedly(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        string expectedContentType)
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer("test")
                .AddQueryType(d => d.Name("Query").Field("foo").Resolve("bar"))
                .UseRequest(
                    _ => _ => throw new InvalidOperationException("Unexpected."),
                    key: "ThrowingMiddleware",
                    after: WellKnownRequestMiddleware.ExceptionMiddleware)
                .AddHttpResponseFormatter(
                    new HttpResponseFormatterOptions
                    {
                        HttpTransportVersion = transportVersion
                    }));
        var client = server.CreateClient();

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri("http://localhost:5000/test"));
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ foo }" });

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
    }

    // A pipeline step that finds the request state an earlier step provides missing is a failure
    // inside the server, and is answered 500 like one.
    [Theory]
    [InlineData("""{ "query": "{ __typename }" }""", Draft20250508)]
    [InlineData("""{ "query": "{ __typename }" }""", September2026)]
    [InlineData("""{ "id": "60ddx_GGk4FDObSa6eK0sg" }""", Draft20250508)]
    [InlineData("""{ "id": "60ddx_GGk4FDObSa6eK0sg" }""", September2026)]
    public async Task Post_Should_ReturnInternalServerError_When_DocumentIsMissingBeforeValidation(
        string body,
        HttpTransportVersion transportVersion)
    {
        // arrange
        var client = GetClient(
            transportVersion,
            WellKnownRequestMiddleware.DocumentValidationMiddleware,
            context => context.OperationDocumentInfo.Document = null);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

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
                Content-Length: 115
                -------------------------->
                Status Code: InternalServerError
                -------------------------->
                {"errors":[{"message":"The query request contains no document or no document id.","extensions":{"code":"HC0015"}}]}
                """);
    }

    [Theory]
    [InlineData(Draft20250508)]
    [InlineData(September2026)]
    public async Task Post_Should_ReturnInternalServerError_When_CachedDocumentIsMissing(
        HttpTransportVersion transportVersion)
    {
        // arrange
        // the first request puts its document into the document cache under its MD5 hash
        var client = GetClient(
            transportVersion,
            WellKnownRequestMiddleware.DocumentValidationMiddleware,
            context =>
            {
                if (context.OperationDocumentInfo.IsCached)
                {
                    context.OperationDocumentInfo.Document = null;
                }
            });

        using var cacheRequest = new HttpRequestMessage(HttpMethod.Post, s_url);
        cacheRequest.Content = new StringContent(
            """{ "query": "{ __typename }" }""",
            Encoding.UTF8,
            "application/json");
        using var cacheResponse = await client.SendAsync(
            cacheRequest,
            TestContext.Current.CancellationToken);
        Assert.Equal(OK, cacheResponse.StatusCode);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = new StringContent(
            """{ "id": "ef5c9e7b1e24de261642083d4e294322" }""",
            Encoding.UTF8,
            "application/json");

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
                Content-Length: 115
                -------------------------->
                Status Code: InternalServerError
                -------------------------->
                {"errors":[{"message":"The query request contains no document or no document id.","extensions":{"code":"HC0015"}}]}
                """);
    }

    // A request that carries only a document ID, sent to a pipeline without persisted
    // operations, is a request error.
    [Theory]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, UnprocessableContent)]
    public async Task Post_Should_ReturnUnprocessableContent_When_DocumentIdIsNotResolved(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer("test")
                .AddQueryType(d => d.Name("Query").Field("foo").Resolve("bar"))
                .AddHttpResponseFormatter(
                    new HttpResponseFormatterOptions
                    {
                        HttpTransportVersion = transportVersion
                    }));
        var client = server.CreateClient();

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri("http://localhost:5000/test"));
        request.Content = new StringContent("""{ "id": "abc" }""", Encoding.UTF8, "application/json");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                $$$"""
                Headers:
                Vary: Accept
                Content-Type: application/graphql-response+json; charset=utf-8
                Content-Length: 115
                -------------------------->
                Status Code: {{{expectedStatusCode}}}
                -------------------------->
                {"errors":[{"message":"The query request contains no document or no document id.","extensions":{"code":"HC0015"}}]}
                """);
    }

    [Theory]
    [InlineData(Draft20250508)]
    [InlineData(September2026)]
    public async Task Post_Should_ReturnInternalServerError_When_DocumentIsMissingBeforeCompilation(
        HttpTransportVersion transportVersion)
    {
        // arrange
        var client = GetClient(
            transportVersion,
            WellKnownRequestMiddleware.OperationCompilerMiddleware,
            context => context.OperationDocumentInfo.Document = null);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });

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
                Content-Length: 104
                -------------------------->
                Status Code: InternalServerError
                -------------------------->
                {"errors":[{"message":"Either no query document exists or the document validation result is invalid."}]}
                """);
    }

    [Theory]
    [InlineData(Draft20250508)]
    [InlineData(September2026)]
    public async Task Post_Should_ReturnInternalServerError_When_OperationIsMissingBeforeExecution(
        HttpTransportVersion transportVersion)
    {
        // arrange
        var client = GetClient(
            transportVersion,
            WellKnownRequestMiddleware.OperationExecutionMiddleware,
            context => context.Features.GetRequired<OperationInfo>().Operation = null);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });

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
                Content-Length: 105
                -------------------------->
                Status Code: InternalServerError
                -------------------------->
                {"errors":[{"message":"Either no compiled operation was found or the variables have not been coerced."}]}
                """);
    }

    [Theory]
    [InlineData("""{ "query": "{ __typename }" }""", Draft20250508)]
    [InlineData("""{ "query": "{ __typename }" }""", September2026)]
    [InlineData("""{ "query": "{ __typename }", "variables": [{}] }""", Draft20250508)]
    [InlineData("""{ "query": "{ __typename }", "variables": [{}] }""", September2026)]
    public async Task Post_Should_ReturnInternalServerError_When_VariablesAreMissingBeforeExecution(
        string body,
        HttpTransportVersion transportVersion)
    {
        // arrange
        var client = GetClient(
            transportVersion,
            WellKnownRequestMiddleware.OperationExecutionMiddleware,
            context => context.VariableValues = []);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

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
                Content-Length: 105
                -------------------------->
                Status Code: InternalServerError
                -------------------------->
                {"errors":[{"message":"Either no compiled operation was found or the variables have not been coerced."}]}
                """);
    }

    [Theory]
    [InlineData("query($id: String!) { human(id: $id) { name } }", Draft20250508, BadRequest)]
    [InlineData(
        "query($id: String!) { human(id: $id) { name } }",
        September2026,
        UnprocessableContent)]
    [InlineData("{ __typename }", Draft20250508, BadRequest)]
    [InlineData("{ __typename }", September2026, UnprocessableContent)]
    public async Task Post_Should_ReturnUnprocessableContent_When_VariableBatchIsEmpty(
        string query,
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = new StringContent(
            $$"""{ "query": "{{query}}", "variables": [] }""",
            Encoding.UTF8,
            "application/json");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                $$$"""
                Headers:
                Vary: Accept
                Content-Type: application/graphql-response+json; charset=utf-8
                Content-Length: 122
                -------------------------->
                Status Code: {{{expectedStatusCode}}}
                -------------------------->
                {"errors":[{"message":"A variable batch request must contain at least one variable set.","extensions":{"code":"HC0009"}}]}
                """);
    }

    [Theory]
    [InlineData(Legacy, OK, ContentType.Json)]
    [InlineData(Draft20250508, BadRequest, ContentType.Json)]
    [InlineData(September2026, UnprocessableContent, ContentType.GraphQLResponse)]
    public async Task Post_Should_ApplyContentTypeRule_When_VariableBatchIsEmpty(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        string expectedContentType)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = new StringContent(
            """{ "query": "{ __typename }", "variables": [] }""",
            Encoding.UTF8,
            "application/json");
        AddAcceptHeader(request, ContentType.Json);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
    }

    [Theory]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, UnprocessableContent)]
    public async Task Get_Should_ReturnUnprocessableContent_When_VariableBatchIsEmpty(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri($"{s_url}?query={Uri.EscapeDataString("{ __typename }")}&variables=%5B%5D"));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                $$$"""
                Headers:
                Vary: Accept
                Content-Type: application/graphql-response+json; charset=utf-8
                Content-Length: 122
                -------------------------->
                Status Code: {{{expectedStatusCode}}}
                -------------------------->
                {"errors":[{"message":"A variable batch request must contain at least one variable set.","extensions":{"code":"HC0009"}}]}
                """);
    }

    [Theory]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, UnprocessableContent)]
    public async Task Post_Should_ReturnUnprocessableContent_When_MultipartVariableBatchIsEmpty(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        const string operations = """{ "query": "{ __typename }", "variables": [] }""";
        var client = GetClient(transportVersion);

        // act
        using var form = new MultipartFormDataContent
        {
            { new StringContent(operations), "operations" },
            { new StringContent("{}"), "map" }
        };
        form.Headers.Add(HttpHeaderKeys.Preflight, "1");

        using var response = await client.PostAsync(
            s_url,
            form,
            TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                $$$"""
                Headers:
                Vary: Accept
                Content-Type: application/graphql-response+json; charset=utf-8
                Content-Length: 122
                -------------------------->
                Status Code: {{{expectedStatusCode}}}
                -------------------------->
                {"errors":[{"message":"A variable batch request must contain at least one variable set.","extensions":{"code":"HC0009"}}]}
                """);
    }

    [Theory]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, UnprocessableContent)]
    public async Task Post_Should_ReturnUnprocessableContent_When_PersistedVariableBatchIsEmpty(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri("http://localhost:5000/graphql/persisted/abc"));
        request.Content = new StringContent(
            """{ "variables": [] }""",
            Encoding.UTF8,
            "application/json");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                $$$"""
                Headers:
                Vary: Accept
                Content-Type: application/graphql-response+json; charset=utf-8
                Content-Length: 122
                -------------------------->
                Status Code: {{{expectedStatusCode}}}
                -------------------------->
                {"errors":[{"message":"A variable batch request must contain at least one variable set.","extensions":{"code":"HC0009"}}]}
                """);
    }

    [Theory]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, UnprocessableContent)]
    public async Task Get_Should_ReturnUnprocessableContent_When_PersistedVariableBatchIsEmpty(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri("http://localhost:5000/graphql/persisted/abc?variables=%5B%5D"));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                $$$"""
                Headers:
                Vary: Accept
                Content-Type: application/graphql-response+json; charset=utf-8
                Content-Length: 122
                -------------------------->
                Status Code: {{{expectedStatusCode}}}
                -------------------------->
                {"errors":[{"message":"A variable batch request must contain at least one variable set.","extensions":{"code":"HC0009"}}]}
                """);
    }

    [Fact]
    public async Task Post_Should_ReturnBadRequest_When_RequestBatchContainsEmptyVariableBatch()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .ModifyServerOptions(o => o.Batching = AllowedBatching.All));
        var client = server.CreateClient();

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = new StringContent(
            """[{ "query": "{ __typename }" }, { "query": "{ __typename }", "variables": [] }]""",
            Encoding.UTF8,
            "application/json");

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
                Content-Length: 122
                -------------------------->
                Status Code: BadRequest
                -------------------------->
                {"errors":[{"message":"A variable batch request must contain at least one variable set.","extensions":{"code":"HC0009"}}]}
                """);
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData("Application/Json")]
    [InlineData("APPLICATION/JSON")]
    [InlineData("application/json; charset=utf-8")]
    [InlineData("Application/JSON; CharSet=UTF-8")]
    public async Task Post_Should_ExecuteRequest_When_ContentTypeCasingVaries(string contentType)
    {
        // arrange
        var client = GetClient(Latest);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = new StringContent("""{"query":"{ __typename }"}""");
        request.Content.Headers.Remove("Content-Type");
        request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);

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
                Content-Length: 31
                -------------------------->
                Status Code: OK
                -------------------------->
                {"data":{"__typename":"Query"}}
                """);
    }

    [Theory]
    [InlineData("application/json-patch+json")]
    [InlineData("multipart/form-data-extended")]
    [InlineData("application/json garbage")]
    [InlineData("multipart/form-data garbage")]
    public async Task Post_Should_NotExecuteRequest_When_ContentTypeDoesNotEndAtTheMediaType(
        string contentType)
    {
        // arrange
        var client = GetClient(Latest);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = new StringContent("""{"query":"{ __typename }"}""");
        request.Content.Headers.Remove("Content-Type");
        request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(NotFound, response.StatusCode);
    }

    // From the September 2026 edition on, a request on the GraphQL endpoint whose method the
    // endpoint does not support is answered 405 with the methods it does support, and a POST
    // request whose Content-Type the endpoint does not support is answered 415. Neither carries
    // a response body.
    [Theory]
    [InlineData(Draft20250508, NotFound, new string[0])]
    [InlineData(September2026, MethodNotAllowed, new[] { "GET", "HEAD", "OPTIONS", "POST" })]
    public async Task Put_Should_ReturnMethodNotAllowed_When_MethodIsUnsupported(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        string[] expectedAllow)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Put, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedAllow, response.Content.Headers.Allow);
        Assert.Empty(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    // OPTIONS asks which methods the endpoint supports and is answered with them.
    [Theory]
    [InlineData(Draft20250508, NotFound, new string[0])]
    [InlineData(September2026, NoContent, new[] { "GET", "HEAD", "OPTIONS", "POST" })]
    public async Task Options_Should_ReturnAllowedMethods_When_EndpointIsRequested(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        string[] expectedAllow)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Options, s_url);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedAllow, response.Content.Headers.Allow);
    }

    [Theory]
    [InlineData(Draft20250508, NotFound, new string[0])]
    [InlineData(September2026, MethodNotAllowed, new[] { "OPTIONS", "POST" })]
    public async Task Get_Should_ReturnMethodNotAllowed_When_GetRequestsAreDisabled(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        string[] expectedAllow)
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s.AddGraphQLServer().AddHttpResponseFormatter(
                new HttpResponseFormatterOptions
                {
                    HttpTransportVersion = transportVersion
                }),
            configureConventions: b => b.WithOptions(o =>
            {
                o.EnableGetRequests = false;
                o.Tool.Enable = false;
            }));
        var client = server.CreateClient();
        var query = Uri.EscapeDataString("{ __typename }");

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri($"{s_url}?query={query}"));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedAllow, response.Content.Headers.Allow);
    }

    // With the Nitro tool on, a GET or HEAD on the endpoint that no GraphQL middleware handled
    // reaches the tool only when its Accept header rates text/html above every GraphQL media
    // type.
    [Theory]
    [InlineData(Legacy, null, NotFound, new string[0])]
    [InlineData(Legacy, "*/*", NotFound, new string[0])]
    [InlineData(Legacy, SpecAccept, NotFound, new string[0])]
    [InlineData(Legacy, LowHtmlAccept, NotFound, new string[0])]
    [InlineData(Legacy, "text/event-stream", NotFound, new string[0])]
    [InlineData(Draft20250508, null, NotFound, new string[0])]
    [InlineData(Draft20250508, "*/*", NotFound, new string[0])]
    [InlineData(Draft20250508, SpecAccept, NotFound, new string[0])]
    [InlineData(Draft20250508, LowHtmlAccept, NotFound, new string[0])]
    [InlineData(Draft20250508, "text/event-stream", NotFound, new string[0])]
    [InlineData(September2026, null, MethodNotAllowed, new[] { "OPTIONS", "POST" })]
    [InlineData(September2026, "*/*", MethodNotAllowed, new[] { "OPTIONS", "POST" })]
    [InlineData(September2026, SpecAccept, MethodNotAllowed, new[] { "OPTIONS", "POST" })]
    [InlineData(September2026, LowHtmlAccept, MethodNotAllowed, new[] { "OPTIONS", "POST" })]
    [InlineData(September2026, "text/event-stream", MethodNotAllowed, new[] { "OPTIONS", "POST" })]
    public async Task Get_Should_ReturnMethodNotAllowed_When_ToolIsOnAndAcceptDoesNotPreferHtml(
        HttpTransportVersion transportVersion,
        string? accept,
        HttpStatusCode expectedStatusCode,
        string[] expectedAllow)
    {
        // arrange
        var client = GetToolClient(transportVersion, enableGetRequests: false);
        var query = Uri.EscapeDataString("{ __typename }");

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri($"{s_url}?query={query}"));

        if (accept is not null)
        {
            request.Headers.TryAddWithoutValidation(HeaderNames.Accept, accept);
        }

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedAllow, response.Content.Headers.Allow);
        Assert.Equal(["Accept"], response.Headers.Vary);
    }

    [Theory]
    [InlineData(Legacy, NotFound, new string[0])]
    [InlineData(Draft20250508, NotFound, new string[0])]
    [InlineData(September2026, MethodNotAllowed, new[] { "OPTIONS", "POST" })]
    public async Task Head_Should_ReturnMethodNotAllowed_When_ToolIsOnAndAcceptDoesNotPreferHtml(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        string[] expectedAllow)
    {
        // arrange
        var client = GetToolClient(transportVersion, enableGetRequests: false);
        var query = Uri.EscapeDataString("{ __typename }");

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Head,
            new Uri($"{s_url}?query={query}"));
        request.Headers.TryAddWithoutValidation(HeaderNames.Accept, SpecAccept);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedAllow, response.Content.Headers.Allow);
        Assert.Equal(["Accept"], response.Headers.Vary);
    }

    [Theory]
    [InlineData(Legacy, NotFound, new string[0])]
    [InlineData(Draft20250508, NotFound, new string[0])]
    [InlineData(September2026, MethodNotAllowed, new[] { "OPTIONS", "POST" })]
    public async Task Get_Should_ReturnMethodNotAllowed_When_ToolIsOnAndPathEndsInSlash(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        string[] expectedAllow)
    {
        // arrange
        var client = GetToolClient(transportVersion, enableGetRequests: false);
        var query = Uri.EscapeDataString("{ __typename }");

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri($"{s_url}/?query={query}"));
        request.Headers.TryAddWithoutValidation(HeaderNames.Accept, SpecAccept);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedAllow, response.Content.Headers.Allow);
        Assert.Equal(["Accept"], response.Headers.Vary);
    }

    [Theory]
    [InlineData(Legacy, "GET")]
    [InlineData(Draft20250508, "GET")]
    [InlineData(September2026, "GET")]
    [InlineData(Legacy, "HEAD")]
    [InlineData(Draft20250508, "HEAD")]
    [InlineData(September2026, "HEAD")]
    public async Task Request_Should_RedirectToTool_When_AcceptPrefersHtml(
        HttpTransportVersion transportVersion,
        string method)
    {
        // arrange
        var client = GetToolClient(transportVersion, enableGetRequests: false);
        var query = Uri.EscapeDataString("{ __typename }");

        // act
        using var request = new HttpRequestMessage(
            new HttpMethod(method),
            new Uri($"{s_url}?query={query}"));
        request.Headers.TryAddWithoutValidation(HeaderNames.Accept, BrowserAccept);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(MovedPermanently, response.StatusCode);
        Assert.Equal(
            new Uri("http://localhost:5000/graphql/?query=%7B%20__typename%20%7D"),
            response.Headers.Location);
        Assert.Equal(["Accept"], response.Headers.Vary);
    }

    // With GET requests on, a GET without GraphQL parameters, such as a health check, reaches
    // the tool only when its Accept header prefers text/html.
    [Theory]
    [InlineData(Legacy)]
    [InlineData(Draft20250508)]
    [InlineData(September2026)]
    public async Task Get_Should_ReturnNotFound_When_RequestHasNoParameters(
        HttpTransportVersion transportVersion)
    {
        // arrange
        var client = GetToolClient(transportVersion, enableGetRequests: true);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Get, s_url);
        request.Headers.TryAddWithoutValidation(HeaderNames.Accept, "*/*");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(NotFound, response.StatusCode);
        Assert.Equal(["Accept"], response.Headers.Vary);
    }

    [Theory]
    [InlineData(Legacy)]
    [InlineData(Draft20250508)]
    [InlineData(September2026)]
    public async Task Get_Should_RedirectToTool_When_RequestHasNoParametersAndAcceptPrefersHtml(
        HttpTransportVersion transportVersion)
    {
        // arrange
        var client = GetToolClient(transportVersion, enableGetRequests: true);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Get, s_url);
        request.Headers.TryAddWithoutValidation(HeaderNames.Accept, BrowserAccept);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(MovedPermanently, response.StatusCode);
        Assert.Equal(new Uri("http://localhost:5000/graphql/"), response.Headers.Location);
        Assert.Equal(["Accept"], response.Headers.Vary);
    }

    // A response the endpoint selects by the Accept header names Accept in Vary (RFC 9110,
    // section 12.5.5).
    [Theory]
    [InlineData(Legacy)]
    [InlineData(Draft20250508)]
    [InlineData(September2026)]
    public async Task Get_Should_ReturnVaryAccept_When_QueryIsExecuted(
        HttpTransportVersion transportVersion)
    {
        // arrange
        var client = GetClient(transportVersion);
        var query = Uri.EscapeDataString("{ __typename }");

        // act
        using var response = await client.GetAsync(
            new Uri($"{s_url}?query={query}"),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(OK, response.StatusCode);
        Assert.Equal(["Accept"], response.Headers.Vary);
    }

    [Theory]
    [InlineData(Legacy)]
    [InlineData(Draft20250508)]
    [InlineData(September2026)]
    public async Task Head_Should_ReturnVaryAccept_When_QueryIsExecuted(
        HttpTransportVersion transportVersion)
    {
        // arrange
        var client = GetClient(transportVersion);
        var query = Uri.EscapeDataString("{ __typename }");

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Head,
            new Uri($"{s_url}?query={query}"));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(OK, response.StatusCode);
        Assert.Equal(["Accept"], response.Headers.Vary);
    }

    [Theory]
    [InlineData(Legacy)]
    [InlineData(Draft20250508)]
    [InlineData(September2026)]
    public async Task Post_Should_ReturnVaryAccept_When_QueryIsExecuted(
        HttpTransportVersion transportVersion)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var response = await client.PostAsync(
            s_url,
            JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" }),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(OK, response.StatusCode);
        Assert.Equal(["Accept"], response.Headers.Vary);
    }

    [Theory]
    [InlineData(Legacy)]
    [InlineData(Draft20250508)]
    [InlineData(September2026)]
    public async Task Query_Should_ReturnVaryAccept_When_QueryIsExecuted(
        HttpTransportVersion transportVersion)
    {
        // arrange
        var client = GetQueryClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(s_queryMethod, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(OK, response.StatusCode);
        Assert.Equal(["Accept"], response.Headers.Vary);
    }

    [Theory]
    [InlineData(Legacy)]
    [InlineData(Draft20250508)]
    [InlineData(September2026)]
    public async Task Post_Should_ReturnVaryAccept_When_AcceptIsNotSupported(
        HttpTransportVersion transportVersion)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });
        request.Headers.TryAddWithoutValidation(HeaderNames.Accept, "text/plain");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(NotAcceptable, response.StatusCode);
        Assert.Equal(["Accept"], response.Headers.Vary);
    }

    [Theory]
    [InlineData(Legacy, OK)]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, BadRequest)]
    public async Task Post_Should_ReturnVaryAccept_When_DocumentCannotBeParsed(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var response = await client.PostAsync(
            s_url,
            JsonContent.Create(new ClientQueryRequest { Query = "{" }),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(["Accept"], response.Headers.Vary);
    }

    [Theory]
    [InlineData(Legacy, NotFound)]
    [InlineData(Draft20250508, NotFound)]
    [InlineData(September2026, MethodNotAllowed)]
    public async Task Get_Should_ReturnVaryAccept_When_GetRequestsAreDisabled(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s.AddGraphQLServer().AddHttpResponseFormatter(
                new HttpResponseFormatterOptions
                {
                    HttpTransportVersion = transportVersion
                }),
            configureConventions: b => b.WithOptions(o =>
            {
                o.EnableGetRequests = false;
                o.Tool.Enable = false;
            }));
        var client = server.CreateClient();
        var query = Uri.EscapeDataString("{ __typename }");

        // act
        using var response = await client.GetAsync(
            new Uri($"{s_url}?query={query}"),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(["Accept"], response.Headers.Vary);
    }

    [Theory]
    [InlineData(Legacy, "OPTIONS")]
    [InlineData(Draft20250508, "OPTIONS")]
    [InlineData(September2026, "OPTIONS")]
    [InlineData(Legacy, "PUT")]
    [InlineData(Draft20250508, "PUT")]
    [InlineData(September2026, "PUT")]
    public async Task Request_Should_NotReturnVary_When_MethodDoesNotSelectResponseByAccept(
        HttpTransportVersion transportVersion,
        string method)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(new HttpMethod(method), s_url);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Empty(response.Headers.Vary);
    }

    [Fact]
    public async Task Upgrade_Should_NotReturnVary_When_WebSocketIsAccepted()
    {
        // arrange
        using var server = CreateStarWarsServer();
        var client = server.CreateWebSocketClient();
        client.SubProtocols.Add("graphql-transport-ws");
        HttpContext? serverContext = null;
        client.ConfigureRequest = request => serverContext = request.HttpContext;

        // act
        using var webSocket = await client.ConnectAsync(
            new Uri("ws://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("graphql-transport-ws", webSocket.SubProtocol);
        Assert.NotNull(serverContext);
        Assert.Empty(serverContext.Response.Headers.Vary.ToArray());
    }

    [Fact]
    public async Task Post_Should_ReturnVaryAccept_When_EndpointIsMappedWithMapGraphQLHttp()
    {
        // arrange
        var server = CreateServer(endpoints => endpoints.MapGraphQLHttp());
        var client = server.CreateClient();

        // act
        using var response = await client.PostAsync(
            s_url,
            JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" }),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(OK, response.StatusCode);
        Assert.Equal(["Accept"], response.Headers.Vary);
    }

    // When QUERY requests are enabled the endpoint lists the method in Allow and advertises the
    // body media type it accepts through Accept-Query (RFC 10008, section 3).
    [Fact]
    public async Task Options_Should_ListQuery_When_QueryRequestsAreEnabled()
    {
        // arrange
        var client = GetQueryClient(September2026);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Options, s_url);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(NoContent, response.StatusCode);
        Assert.Equal(["GET", "HEAD", "OPTIONS", "POST", "QUERY"], response.Content.Headers.Allow);
        Assert.Equal(["application/json"], response.Headers.GetValues("Accept-Query"));
    }

    [Fact]
    public async Task Options_Should_NotReturnAcceptQuery_When_QueryRequestsAreDisabled()
    {
        // arrange
        var client = GetClient(September2026);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Options, s_url);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(NoContent, response.StatusCode);
        Assert.False(response.Headers.Contains("Accept-Query"));
    }

    [Fact]
    public async Task Put_Should_ListQuery_When_QueryRequestsAreEnabled()
    {
        // arrange
        var client = GetQueryClient(September2026);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Put, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(MethodNotAllowed, response.StatusCode);
        Assert.Equal(["GET", "HEAD", "OPTIONS", "POST", "QUERY"], response.Content.Headers.Allow);
        Assert.Equal(["application/json"], response.Headers.GetValues("Accept-Query"));
    }

    [Fact]
    public async Task Get_Should_ListQuery_When_GetRequestsAreDisabled()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s.AddGraphQLServer().AddHttpResponseFormatter(
                new HttpResponseFormatterOptions
                {
                    HttpTransportVersion = September2026
                }),
            configureConventions: b => b.WithOptions(o =>
            {
                o.EnableGetRequests = false;
                o.EnableQueryRequests = true;
                o.Tool.Enable = false;
            }));
        var client = server.CreateClient();
        var query = Uri.EscapeDataString("{ __typename }");

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri($"{s_url}?query={query}"));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(MethodNotAllowed, response.StatusCode);
        Assert.Equal(["OPTIONS", "POST", "QUERY"], response.Content.Headers.Allow);
        Assert.Equal(["application/json"], response.Headers.GetValues("Accept-Query"));
    }

    // A QUERY request the endpoint does not accept because of its Content-Type is a 415 that
    // names the accepted media type. Without QUERY enabled the method itself is refused.
    [Theory]
    [InlineData(Draft20250508, NotFound, false)]
    [InlineData(September2026, UnsupportedMediaType, true)]
    public async Task Query_Should_ReturnUnsupportedMediaType_When_ContentTypeIsUnsupported(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        bool expectAcceptQuery)
    {
        // arrange
        var client = GetQueryClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(s_queryMethod, s_url);
        request.Content = new StringContent("{ __typename }", Encoding.UTF8, "text/plain");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectAcceptQuery, response.Headers.Contains("Accept-Query"));
        Assert.Empty(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(Draft20250508, NotFound)]
    [InlineData(September2026, UnsupportedMediaType)]
    public async Task Query_Should_ReturnUnsupportedMediaType_When_ContentTypeIsMissing(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetQueryClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(s_queryMethod, s_url);
        request.Content = new ByteArrayContent("""{ "query": "{ __typename }" }"""u8.ToArray());
        request.Content.Headers.ContentType = null;

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
    }

    [Theory]
    [InlineData(Draft20250508, NotFound, new string[0])]
    [InlineData(September2026, MethodNotAllowed, new[] { "GET", "HEAD", "OPTIONS", "POST" })]
    public async Task Query_Should_ReturnMethodNotAllowed_When_QueryRequestsAreDisabled(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        string[] expectedAllow)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(s_queryMethod, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedAllow, response.Content.Headers.Allow);
        Assert.False(response.Headers.Contains("Accept-Query"));
    }

    [Theory]
    [InlineData(Draft20250508, NotFound)]
    [InlineData(September2026, UnsupportedMediaType)]
    public async Task Post_Should_ReturnUnsupportedMediaType_When_ContentTypeIsUnsupported(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = new StringContent("{ __typename }", Encoding.UTF8, "text/plain");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Empty(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    // The 405 and 415 answers are for the GraphQL endpoint itself. A request below it is
    // answered 404 as before.
    [Fact]
    public async Task Put_Should_ReturnNotFound_When_PathIsBelowTheGraphQLEndpoint()
    {
        // arrange
        var client = GetClient(September2026);

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Put,
            new Uri("http://localhost:5000/graphql/other"));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Get_Should_ReturnAllowHeader_When_OperationKindIsNotAllowed()
    {
        // arrange
        var client = GetClient(Latest);
        var query = Uri.EscapeDataString("mutation { __typename }");

        // act
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"{s_url}?query={query}"));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(MethodNotAllowed, response.StatusCode);
        Assert.Equal(["POST"], response.Content.Headers.Allow);
    }

    // While queries are refused over POST, a query refused over GET lists the methods that serve
    // queries, which leaves out POST.
    [Theory]
    [InlineData("GET", true, new[] { "QUERY" }, "application/json")]
    [InlineData("GET", false, new string[0], null)]
    [InlineData("HEAD", true, new[] { "QUERY" }, "application/json")]
    public async Task Get_Should_ListMethodsThatServeQueries_When_QueryIsRefused(
        string method,
        bool enableQueryRequests,
        string[] expectedAllow,
        string? expectedAcceptQuery)
    {
        // arrange
        var client = GetQueriesOverPostDisabledClient(
            Latest,
            o =>
            {
                o.AllowedGetOperations = AllowedGetOperations.Subscription;
                o.EnableQueryRequests = enableQueryRequests;
            });
        var query = Uri.EscapeDataString("{ __typename }");

        // act
        using var request = new HttpRequestMessage(
            new HttpMethod(method),
            new Uri($"{s_url}?query={query}"));
        AddAcceptHeader(request, "application/graphql-response+json");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(MethodNotAllowed, response.StatusCode);
        Assert.True(response.Content.Headers.NonValidated.Contains("Allow"));
        Assert.Equal(expectedAllow, response.Content.Headers.Allow);
        Assert.Equal(expectedAcceptQuery, GetAcceptQuery(response));
    }

    [Fact]
    public async Task Get_Should_ListPost_When_MutationIsRefusedAndQueriesOverPostAreOff()
    {
        // arrange
        var client = GetQueriesOverPostDisabledClient(Latest);
        var query = Uri.EscapeDataString("mutation { __typename }");

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri($"{s_url}?query={query}"));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(MethodNotAllowed, response.StatusCode);
        Assert.Equal(["POST"], response.Content.Headers.Allow);
    }

    // From the September 2026 edition on, a client that accepts only application/json is answered
    // as if it had asked for application/graphql-response+json, and only a 2xx response carries
    // application/json as its Content-Type.
    [Theory]
    [InlineData(Draft20250508, OK, ContentType.Json, new string[0])]
    [InlineData(September2026, MethodNotAllowed, ContentType.GraphQLResponse, new[] { "POST" })]
    public async Task Get_Should_UseSpecStatusCodeForJson_When_MutationIsNotAllowed(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        string expectedContentType,
        string[] expectedAllow)
    {
        // arrange
        var client = GetClient(transportVersion);
        var query = Uri.EscapeDataString("mutation { __typename }");

        // act
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri($"{s_url}?query={query}"));
        AddAcceptHeader(request, "application/json");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
        Assert.Equal(expectedAllow, response.Content.Headers.Allow);
    }

    // With queries refused over POST, a refused query gets the status a mutation refused over GET
    // gets, and only its 405 lists the methods that serve queries.
    [Theory]
    [InlineData(
        Legacy,
        "application/graphql-response+json",
        MethodNotAllowed,
        new[] { "GET", "HEAD", "QUERY" },
        "application/json")]
    [InlineData(Legacy, "application/json", OK, new string[0], null)]
    [InlineData(Legacy, null, OK, new string[0], null)]
    [InlineData(
        Draft20250508,
        "application/graphql-response+json",
        MethodNotAllowed,
        new[] { "GET", "HEAD", "QUERY" },
        "application/json")]
    [InlineData(Draft20250508, "application/json", OK, new string[0], null)]
    [InlineData(
        Draft20250508,
        null,
        MethodNotAllowed,
        new[] { "GET", "HEAD", "QUERY" },
        "application/json")]
    [InlineData(
        September2026,
        "application/graphql-response+json",
        MethodNotAllowed,
        new[] { "GET", "HEAD", "QUERY" },
        "application/json")]
    [InlineData(
        September2026,
        "application/json",
        MethodNotAllowed,
        new[] { "GET", "HEAD", "QUERY" },
        "application/json")]
    [InlineData(
        September2026,
        null,
        MethodNotAllowed,
        new[] { "GET", "HEAD", "QUERY" },
        "application/json")]
    [InlineData(September2026, "text/event-stream", OK, new string[0], null)]
    public async Task Post_Should_ListMethodsThatServeQueries_When_QueryIsRefused(
        HttpTransportVersion transportVersion,
        string? acceptHeader,
        HttpStatusCode expectedStatusCode,
        string[] expectedAllow,
        string? expectedAcceptQuery)
    {
        // arrange
        var client = GetQueriesOverPostDisabledClient(
            transportVersion,
            o => o.EnableQueryRequests = true);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url)
        {
            Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" })
        };
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(
            expectedStatusCode is MethodNotAllowed,
            response.Content.Headers.NonValidated.Contains("Allow"));
        Assert.Equal(expectedAllow, response.Content.Headers.Allow);
        Assert.Equal(expectedAcceptQuery, GetAcceptQuery(response));
    }

    // The 405 lists the methods that serve queries on the endpoint, and an empty Allow when none
    // does.
    [Theory]
    [InlineData(true, AllowedGetOperations.Query, true, new[] { "GET", "HEAD", "QUERY" })]
    [InlineData(true, AllowedGetOperations.Query, false, new[] { "GET", "HEAD" })]
    [InlineData(false, AllowedGetOperations.Query, true, new[] { "QUERY" })]
    [InlineData(false, AllowedGetOperations.Query, false, new string[0])]
    [InlineData(true, AllowedGetOperations.None, false, new string[0])]
    public async Task Post_Should_ListConfiguredMethods_When_QueryIsRefused(
        bool enableGetRequests,
        AllowedGetOperations allowedGetOperations,
        bool enableQueryRequests,
        string[] expectedAllow)
    {
        // arrange
        var client = GetQueriesOverPostDisabledClient(
            September2026,
            o =>
            {
                o.EnableGetRequests = enableGetRequests;
                o.AllowedGetOperations = allowedGetOperations;
                o.EnableQueryRequests = enableQueryRequests;
            });

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url)
        {
            Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" })
        };
        AddAcceptHeader(request, "application/graphql-response+json");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(MethodNotAllowed, response.StatusCode);
        Assert.True(response.Content.Headers.NonValidated.Contains("Allow"));
        Assert.Equal(expectedAllow, response.Content.Headers.Allow);
    }

    // A QUERY request runs query operations only. A mutation is refused before execution with
    // 422, which the application/json rule of the older revisions turns into 200.
    [Theory]
    [InlineData(
        Legacy,
        ContentType.GraphQLResponse,
        UnprocessableContent,
        ContentType.GraphQLResponse)]
    [InlineData(Legacy, ContentType.Json, OK, ContentType.Json)]
    [InlineData(
        Draft20250508,
        ContentType.GraphQLResponse,
        UnprocessableContent,
        ContentType.GraphQLResponse)]
    [InlineData(Draft20250508, ContentType.Json, OK, ContentType.Json)]
    [InlineData(
        September2026,
        ContentType.GraphQLResponse,
        UnprocessableContent,
        ContentType.GraphQLResponse)]
    [InlineData(September2026, ContentType.Json, UnprocessableContent, ContentType.GraphQLResponse)]
    public async Task Query_Should_ReturnUnprocessableContent_When_MutationIsSent(
        HttpTransportVersion transportVersion,
        string acceptHeader,
        HttpStatusCode expectedStatusCode,
        string expectedContentType)
    {
        // arrange
        var client = GetQueryClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(s_queryMethod, s_url);
        request.Content = new StringContent(
            """{ "query": "mutation { __typename }" }""",
            Encoding.UTF8,
            "application/json");
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
        Assert.Empty(response.Content.Headers.Allow);
        Assert.Equal(
            """{"errors":[{"message":"The specified operation kind is not allowed."}]}""",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    // A QUERY request runs query operations only. A subscription is refused before execution
    // with 422, which the application/json rule of the older revisions turns into 200.
    [Theory]
    [InlineData(
        Legacy,
        GraphQLResponseAndEventStream,
        UnprocessableContent,
        ContentType.GraphQLResponse)]
    [InlineData(Legacy, ContentType.Json, OK, ContentType.Json)]
    [InlineData(
        Draft20250508,
        GraphQLResponseAndEventStream,
        UnprocessableContent,
        ContentType.GraphQLResponse)]
    [InlineData(Draft20250508, ContentType.Json, OK, ContentType.Json)]
    [InlineData(
        September2026,
        GraphQLResponseAndEventStream,
        UnprocessableContent,
        ContentType.GraphQLResponse)]
    [InlineData(September2026, ContentType.Json, UnprocessableContent, ContentType.GraphQLResponse)]
    public async Task Query_Should_ReturnUnprocessableContent_When_SubscriptionIsSent(
        HttpTransportVersion transportVersion,
        string acceptHeader,
        HttpStatusCode expectedStatusCode,
        string expectedContentType)
    {
        // arrange
        var client = GetQueryClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(s_queryMethod, s_url);
        request.Content = new StringContent(
            """{ "query": "subscription { delay(count: 1, delay: 15000) }" }""",
            Encoding.UTF8,
            "application/json");
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
        Assert.Empty(response.Content.Headers.Allow);
        Assert.Equal(
            """{"errors":[{"message":"The specified operation kind is not allowed."}]}""",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    // An empty request array is read but is not a well-formed GraphQL over HTTP request.
    [Theory]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, UnprocessableContent)]
    public async Task Query_Should_ReturnUnprocessableContent_When_BodyIsEmptyArray(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetQueryClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(s_queryMethod, s_url);
        request.Content = new StringContent(EmptyBatchRequest, Encoding.UTF8, "application/json");
        AddAcceptHeader(request, ContentType.GraphQLResponse);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(ContentType.GraphQLResponse, response.Content.Headers.ContentType?.ToString());
        Assert.Equal(
            """{"errors":[{"message":"Invalid GraphQL Request.","extensions":{"code":"HC0009"}}]}""",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, UnprocessableContent)]
    public async Task Query_Should_ReturnUnprocessableContent_When_VariableBatchIsEmpty(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetQueryClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(s_queryMethod, s_url);
        request.Content = new StringContent(
            """{ "query": "{ __typename }", "variables": [] }""",
            Encoding.UTF8,
            "application/json");
        AddAcceptHeader(request, ContentType.GraphQLResponse);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                $$$"""
                Headers:
                Vary: Accept
                Content-Type: application/graphql-response+json; charset=utf-8
                Content-Length: 122
                -------------------------->
                Status Code: {{{expectedStatusCode}}}
                -------------------------->
                {"errors":[{"message":"A variable batch request must contain at least one variable set.","extensions":{"code":"HC0009"}}]}
                """);
    }

    [Theory]
    [InlineData(Latest)]
    [InlineData(Legacy)]
    public async Task Query_Should_ReturnBareNotAcceptable_When_EveryMediaTypeIsRejected(
        HttpTransportVersion transportVersion)
    {
        // arrange
        var client = GetQueryClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(s_queryMethod, s_url);
        request.Content = new StringContent(
            """{ "query": "{ __typename }" }""",
            Encoding.UTF8,
            "application/json");
        AddAcceptHeader(request, "application/graphql-response+json;q=0");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(NotAcceptable, response.StatusCode);
        Assert.Null(response.Content.Headers.ContentType);
        Assert.Empty(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    // A body without a JSON token is one the server cannot read and is 400 under every revision.
    [Theory]
    [InlineData(Draft20250508)]
    [InlineData(September2026)]
    public async Task Query_Should_ReturnBadRequest_When_BodyHasNoJsonToken(
        HttpTransportVersion transportVersion)
    {
        // arrange
        var client = GetQueryClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(s_queryMethod, s_url);
        request.Content = new StringContent("   ", Encoding.UTF8, "application/json");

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
                Content-Length: 80
                -------------------------->
                Status Code: BadRequest
                -------------------------->
                {"errors":[{"message":"Invalid JSON document.","extensions":{"code":"HC0012"}}]}
                """);
    }

    [Theory]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, RequestEntityTooLarge)]
    public async Task Query_Should_ReturnContentTooLarge_When_BodyExceedsMaxRequestSize(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetSizeLimitedClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(s_queryMethod, s_url);
        request.Content = new StringContent(s_oversizedRequest, Encoding.UTF8, "application/json");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(ContentType.GraphQLResponse, response.Content.Headers.ContentType?.ToString());
    }

    [Theory]
    [InlineData(Draft20250508, BadRequest)]
    [InlineData(September2026, RequestEntityTooLarge)]
    public async Task Query_Should_ReturnContentTooLarge_When_BodyExceedsServerLimit(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode)
    {
        // arrange
        var client = GetServerBodyLimitedClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(s_queryMethod, s_url);
        request.Content = new StringContent(
            """{ "query": "{ __typename }" }""",
            Encoding.UTF8,
            "application/json");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        body.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The request body exceeds the maximum size the server accepts.",
                  "extensions": {
                    "code": "HC0136"
                  }
                }
              ]
            }
            """);
    }

    // A document that cannot be parsed in a QUERY request is answered on the same terms as one
    // in a POST request.
    [Theory]
    [InlineData(null, Draft20250508, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(ContentType.Json, Draft20250508, OK, ContentType.Json)]
    [InlineData(ContentType.Json, September2026, BadRequest, ContentType.GraphQLResponse)]
    public async Task Query_Should_ApplyContentTypeRule_When_DocumentCannotBeParsed(
        string? acceptHeader,
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        string expectedContentType)
    {
        // arrange
        var client = GetQueryClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(s_queryMethod, s_url);
        request.Content = new StringContent(
            """{ "query": "{" }""",
            Encoding.UTF8,
            "application/json");
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
    }

    [Fact]
    public async Task Post_Should_NotReturnAllowHeader_When_FormatterOverridesStatusCode()
    {
        // arrange
        var server = CreateStarWarsServer(
            configureServices: s => s.AddGraphQLServer()
                .AddHttpResponseFormatter<MethodNotAllowedResponseFormatter>());
        var client = server.CreateClient();

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(MethodNotAllowed, response.StatusCode);
        Assert.Empty(response.Content.Headers.Allow);
    }

    [Theory]
    [InlineData("application/json;q=1.0, application/graphql-response+json;q=0.1", ContentType.Json)]
    [InlineData("application/graphql-response+json;q=0.1, application/json", ContentType.Json)]
    [InlineData("application/json;q=0.1, application/graphql-response+json;q=1.0", ContentType.GraphQLResponse)]
    [InlineData("application/graphql-response+json;q=0, application/json", ContentType.Json)]
    [InlineData("application/json, application/graphql-response+json", ContentType.GraphQLResponse)]
    public async Task SingleResult_Should_SelectHighestQualityMediaType(
        string acceptHeader,
        string expectedContentType)
    {
        // arrange
        var client = GetClient(Latest);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(OK, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
    }

    [Theory]
    [InlineData("application/graphql-response+json;q=0")]
    [InlineData("application/json;q=0, application/graphql-response+json;q=0")]
    public async Task SingleResult_Should_ReturnNotAcceptable_When_EveryMediaTypeIsRejected(
        string acceptHeader)
    {
        // arrange
        var client = GetClient(Latest);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Snapshot
            .Create()
            .Add(response)
            .MatchInline(
                """
                Headers:
                Vary: Accept
                -------------------------->
                Status Code: NotAcceptable
                -------------------------->

                """);
    }

    // The streaming media types carry incremental results only, so a single result has no
    // format to be written in when the client accepts nothing else.
    [Theory]
    [InlineData("application/graphql-response+jsonl")]
    [InlineData("application/jsonl")]
    public async Task SingleResult_Should_ReturnBareNotAcceptable_When_OnlyAStreamFormatIsAccepted(
        string acceptHeader)
    {
        // arrange
        var client = GetClient(Latest);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(NotAcceptable, response.StatusCode);
        Assert.Null(response.Content.Headers.ContentType);
        Assert.Empty(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    // For a single result, */* covers the two JSON media types only, so a client that rejects
    // both and names no other media type has no format to be written in.
    [Theory]
    [InlineData(
        "application/graphql-response+json;q=0, application/json;q=0, */*;q=1",
        Legacy)]
    [InlineData(
        "application/graphql-response+json;q=0, application/json;q=0, */*;q=1",
        Draft20250508)]
    [InlineData(
        "application/graphql-response+json;q=0, application/json;q=0, */*;q=1",
        September2026)]
    [InlineData(
        "application/graphql-response+json;q=0, application/json;q=0, multipart/mixed;q=0, */*",
        Legacy)]
    [InlineData(
        "application/graphql-response+json;q=0, application/json;q=0, multipart/mixed;q=0, */*",
        Draft20250508)]
    [InlineData(
        "application/graphql-response+json;q=0, application/json;q=0, multipart/mixed;q=0, */*",
        September2026)]
    [InlineData("application/*;q=0, */*", Legacy)]
    [InlineData("application/*;q=0, */*", Draft20250508)]
    [InlineData("application/*;q=0, */*", September2026)]
    public async Task SingleResult_Should_ReturnBareNotAcceptable_When_OnlyWildcardAcceptsEnvelopes(
        string acceptHeader,
        HttpTransportVersion serverTransportVersion)
    {
        // arrange
        var client = GetClient(serverTransportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(NotAcceptable, response.StatusCode);
        Assert.Null(response.Content.Headers.ContentType);
        Assert.Empty(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    // For a single result, */* does not rate multipart/mixed or text/event-stream, so a JSON
    // media type the client accepts is selected at any quality.
    [Theory]
    [InlineData(Legacy)]
    [InlineData(Draft20250508)]
    [InlineData(September2026)]
    public async Task SingleResult_Should_SelectGraphQLResponse_When_WildcardRatesEnvelopesHigher(
        HttpTransportVersion serverTransportVersion)
    {
        // arrange
        var client = GetClient(serverTransportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });
        AddAcceptHeader(
            request,
            "application/graphql-response+json;q=0.1, application/json;q=0.1, */*");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(OK, response.StatusCode);
        Assert.Equal(ContentType.GraphQLResponse, response.Content.Headers.ContentType?.ToString());
    }

    // Naming multipart/mixed or text/event-stream, or its type/* range, makes it a format for a
    // single result at the quality the client gave it.
    [Theory]
    [InlineData("application/json;q=0.5, multipart/mixed", ContentType.MultiPartMixed)]
    [InlineData("application/json;q=0.5, multipart/*", ContentType.MultiPartMixed)]
    [InlineData("application/json;q=0.5, text/event-stream", ContentType.EventStream)]
    [InlineData(
        "application/graphql-response+json;q=0, application/json;q=0, multipart/mixed, */*",
        ContentType.MultiPartMixed)]
    [InlineData(
        "application/graphql-response+json;q=0, application/json;q=0, multipart/*, */*",
        ContentType.MultiPartMixed)]
    [InlineData(
        "application/graphql-response+json;q=0, application/json;q=0, text/event-stream, */*",
        ContentType.EventStream)]
    public async Task SingleResult_Should_SelectNamedEnvelope_When_ItOutranksJson(
        string acceptHeader,
        string expectedContentType)
    {
        // arrange
        var client = GetClient(Latest);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(OK, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
    }

    [Fact]
    public async Task SingleResult_Should_NotSelectMediaType_When_ASpecificRangeRejectsIt()
    {
        // arrange
        var client = GetClient(Latest);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });
        AddAcceptHeader(request, "application/graphql-response+json;q=0, */*;q=1");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.NotEqual(
            ContentType.GraphQLResponse,
            response.Content.Headers.ContentType?.ToString());
    }

    // An Accept header the server cannot parse is disregarded, and the response uses the media
    // type the configured transport serves by default. The legacy transport answers 200 there:
    // the specification scopes its 200-for-everything rule to a well-formed request, but allows
    // a 2xx for an invalid one using application/json, which is what that transport opts into.
    [Theory]
    [InlineData(Latest, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(Legacy, OK, ContentType.Json)]
    public async Task Get_Should_AnswerInServerChoice_When_AcceptHeaderCannotBeParsed(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        string expectedContentType)
    {
        // arrange
        var client = GetClient(transportVersion);
        var url = new Uri($"{s_url}?query={Uri.EscapeDataString("{ __typename }")}");

        // act
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Accept", "unsupported");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
    }

    // The POST path disregards an unparseable Accept header on the same terms as the GET path.
    [Theory]
    [InlineData(Latest, BadRequest, ContentType.GraphQLResponse)]
    [InlineData(Legacy, OK, ContentType.Json)]
    public async Task Post_Should_AnswerInServerChoice_When_AcceptHeaderCannotBeParsed(
        HttpTransportVersion transportVersion,
        HttpStatusCode expectedStatusCode,
        string expectedContentType)
    {
        // arrange
        var client = GetClient(transportVersion);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });
        request.Headers.TryAddWithoutValidation("Accept", "unsupported");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expectedStatusCode, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
    }

    // The legacy transport is pinned alongside the current one because it does not soften this
    // case: its 2xx-for-everything allowance covers responses that use application/json, and a
    // client that accepts nothing the server can write leaves no body for it to apply to.
    [Theory]
    [InlineData(Latest)]
    [InlineData(Legacy)]
    public async Task Get_Should_ReturnBareNotAcceptable_When_EveryMediaTypeIsRejected(
        HttpTransportVersion transportVersion)
    {
        // arrange
        var client = GetClient(transportVersion);
        var url = new Uri($"{s_url}?query={Uri.EscapeDataString("{ __typename }")}");

        // act
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        AddAcceptHeader(request, "application/graphql-response+json;q=0");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(NotAcceptable, response.StatusCode);
        Assert.Null(response.Content.Headers.ContentType);
        Assert.Empty(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Head_Should_ReturnAllowHeader_When_OperationKindIsNotAllowed()
    {
        // arrange
        var client = GetClient(Latest);
        var query = Uri.EscapeDataString("mutation { __typename }");

        // act
        using var request = new HttpRequestMessage(HttpMethod.Head, new Uri($"{s_url}?query={query}"));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(MethodNotAllowed, response.StatusCode);
        Assert.Equal(["POST"], response.Content.Headers.Allow);
    }

    // Section 12.5.1 assigns no meaning to the order of equally acceptable ranges, so the server
    // chooses: a range it treats as a request beats one it treats as a fallback, and between two
    // requests, the one the client wrote first wins. A wildcard requests the transport default,
    // which on the legacy transport is application/json, so it competes with a named GraphQL
    // media type.
    [Theory]
    [InlineData("application/graphql-response+json, application/*", ContentType.GraphQLResponse)]
    [InlineData("application/graphql-response+json, */*", ContentType.GraphQLResponse)]
    [InlineData("application/*, application/graphql-response+json", ContentType.Json)]
    [InlineData("*/*, application/graphql-response+json", ContentType.Json)]
    public async Task SingleResult_Should_SelectTheEarlierRange_When_DefaultCompetesWithNamedType(
        string acceptHeader,
        string expectedContentType)
    {
        // arrange
        var client = GetClient(Legacy);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(OK, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
    }

    // RFC 9110, section 12.5.1 resolves a media type's quality against the most specific range
    // that matches it, so a named range overrides a wildcard whether it raises the quality or
    // removes the type altogether.
    [Theory]
    [InlineData("*/*;q=0, application/*;q=1", ContentType.GraphQLResponse)]
    [InlineData("*/*;q=1, application/graphql-response+json;q=0.5", ContentType.Json)]
    [InlineData(
        "application/*;q=0, application/graphql-response+json;q=1",
        ContentType.GraphQLResponse)]
    [InlineData("text/*, application/graphql-response+json;q=0.5", ContentType.EventStream)]
    public async Task SingleResult_Should_ResolveQualityAgainstTheMostSpecificRange(
        string acceptHeader,
        string expectedContentType)
    {
        // arrange
        var client = GetClient(Latest);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(new ClientQueryRequest { Query = "{ __typename }" });
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(OK, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
    }

    [Theory]
    [InlineData("text/*", "text/event-stream; charset=utf-8")]
    [InlineData("text/*;q=0, */*;q=1", "application/graphql-response+jsonl; charset=utf-8")]
    public async Task Subscription_Should_ResolveQualityAgainstTheMostSpecificRange(
        string acceptHeader,
        string expectedContentType)
    {
        // arrange
        var client = GetClient(Latest);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(
            new ClientQueryRequest { Query = "subscription { delay(count: 1, delay: 15000) }" });
        AddAcceptHeader(request, acceptHeader);

        using var response = await client.SendAsync(
            request,
            ResponseHeadersRead,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(OK, response.StatusCode);
        Assert.Equal(expectedContentType, response.Content.Headers.ContentType?.ToString());
    }

    [Fact]
    public async Task DeferredResult_Should_SelectAcceptableFormat_When_WildcardOutranksRejections()
    {
        // arrange
        var client = GetClient(Latest);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(
            new ClientQueryRequest { Query = "{ ... @defer { __typename } }" });
        AddAcceptHeader(request, "multipart/mixed;q=0, text/event-stream;q=0, */*;q=1");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(OK, response.StatusCode);
        Assert.Equal(
            ContentType.GraphQLResponseStream,
            response.Content.Headers.ContentType?.ToString());
    }

    // The request flags are validated before the operation runs and cannot know which result
    // kind it will produce, so a header that is acceptable for a plain query and acceptable for
    // nothing a deferred result can be written in reaches the formatter with no usable format.
    [Fact]
    public async Task DeferredResult_Should_ExplainNotAcceptable_When_DefaultFormatIsAcceptable()
    {
        // arrange
        var client = GetClient(Latest);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(
            new ClientQueryRequest { Query = "{ ... @defer { __typename } }" });
        AddAcceptHeader(
            request,
            "multipart/mixed;q=0, text/event-stream;q=0, application/graphql-response+jsonl;q=0, "
            + "application/jsonl;q=0, */*;q=1");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(NotAcceptable, response.StatusCode);
        Assert.Equal(ContentType.GraphQLResponse, response.Content.Headers.ContentType?.ToString());
        Assert.Contains(
            "HC0063",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DeferredResult_Should_ReturnBareNotAcceptable_When_DefaultFormatIsRejected()
    {
        // arrange
        var client = GetClient(Latest);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Post, s_url);
        request.Content = JsonContent.Create(
            new ClientQueryRequest { Query = "{ ... @defer { __typename } }" });
        AddAcceptHeader(
            request,
            "application/*;q=0, multipart/mixed;q=0, text/event-stream;q=0, */*;q=1");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(NotAcceptable, response.StatusCode);
        Assert.Null(response.Content.Headers.ContentType);
        Assert.Empty(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Get_Should_NotAdvertiseAllow_When_PostCannotServeTheOperationKind()
    {
        // arrange
        var client = GetClient(Latest);
        var query = Uri.EscapeDataString("subscription { delay(count: 2, delay: 15000) }");

        // act
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"{s_url}?query={query}"));
        AddAcceptHeader(request, ContentType.GraphQLResponse);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(NotAcceptable, response.StatusCode);
        Assert.Empty(response.Content.Headers.Allow);
    }

    [Fact]
    public async Task Get_Should_ReturnNotAcceptable_When_DeferredMutationIsNotStreamable()
    {
        // arrange
        var client = GetClient(Latest);
        var query = Uri.EscapeDataString(
            """
            mutation {
                createReview(episode: NEW_HOPE, review: { stars: 5, commentary: "good" }) {
                    ... @defer { commentary }
                }
            }
            """);

        // act
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"{s_url}?query={query}"));
        AddAcceptHeader(request, ContentType.GraphQLResponse);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(NotAcceptable, response.StatusCode);
        Assert.Empty(response.Content.Headers.Allow);
    }

    // Content suppression for HEAD is the HTTP server's responsibility and TestServer,
    // unlike Kestrel, does not emulate it, so only the status and headers are compared.
    [Fact]
    public async Task Head_Should_AnswerAsGet_When_QueryIsSupplied()
    {
        // arrange
        var client = GetClient(Latest);
        var url = new Uri($"{s_url}?query={Uri.EscapeDataString("{ __typename }")}");

        // act
        using var getRequest = new HttpRequestMessage(HttpMethod.Get, url);
        using var getResponse = await client.SendAsync(getRequest, TestContext.Current.CancellationToken);

        using var headRequest = new HttpRequestMessage(HttpMethod.Head, url);
        using var headResponse = await client.SendAsync(headRequest, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(OK, getResponse.StatusCode);
        Assert.Equal(getResponse.StatusCode, headResponse.StatusCode);
        Assert.Equal(
            getResponse.Content.Headers.ContentType?.ToString(),
            headResponse.Content.Headers.ContentType?.ToString());
    }

    private HttpClient GetClient(HttpTransportVersion serverTransportVersion)
    {
        var server = CreateStarWarsServer(
            configureServices: s => s.AddGraphQLServer().AddHttpResponseFormatter(
                new HttpResponseFormatterOptions
                {
                    HttpTransportVersion = serverTransportVersion
                }));

        return server.CreateClient();
    }

    private HttpClient GetClient(
        HttpTransportVersion serverTransportVersion,
        string nextMiddleware,
        Action<Execution.RequestContext> modifyContext)
    {
        var server = CreateStarWarsServer(
            configureServices: s => s
                .AddGraphQLServer()
                .UseRequest(
                    next => context =>
                    {
                        modifyContext(context);
                        return next(context);
                    },
                    key: "ModifyContext",
                    before: nextMiddleware)
                .AddHttpResponseFormatter(
                    new HttpResponseFormatterOptions
                    {
                        HttpTransportVersion = serverTransportVersion
                    }));

        return server.CreateClient();
    }

    private HttpClient GetQueryClient(HttpTransportVersion serverTransportVersion)
    {
        var server = CreateStarWarsServer(
            configureServices: s => s.AddGraphQLServer().AddHttpResponseFormatter(
                new HttpResponseFormatterOptions
                {
                    HttpTransportVersion = serverTransportVersion
                }),
            configureConventions: b => b.WithOptions(o => o.EnableQueryRequests = true));

        return server.CreateClient();
    }

    private HttpClient GetQueriesOverPostDisabledClient(
        HttpTransportVersion serverTransportVersion,
        Action<GraphQLServerOptions>? configureOptions = null)
    {
        var server = CreateStarWarsServer(
            configureServices: s => s.AddGraphQLServer().AddHttpResponseFormatter(
                new HttpResponseFormatterOptions
                {
                    HttpTransportVersion = serverTransportVersion
                }),
            configureConventions: b => b.WithOptions(
                o =>
                {
                    o.EnableQueriesOverPost = false;
                    configureOptions?.Invoke(o);
                }));

        return server.CreateClient();
    }

    private HttpClient GetSizeLimitedClient(HttpTransportVersion serverTransportVersion)
    {
        var server = ServerFactory.Create(
            services => services
                .AddRouting()
                .AddGraphQLServer(maxAllowedRequestSize: MaxAllowedRequestSize)
                .AddQueryType(d => d.Field("greeting").Type<StringType>().Resolve("Hello"))
                .AddHttpResponseFormatter(
                    new HttpResponseFormatterOptions
                    {
                        HttpTransportVersion = serverTransportVersion
                    }),
            app => app
                .UseRouting()
                .UseEndpoints(
                    endpoints =>
                    {
                        endpoints.MapGraphQLPersistedOperations();
                        endpoints.MapGraphQL().WithOptions(o => o.EnableQueryRequests = true);
                    }));

        return server.CreateClient();
    }

    private HttpClient GetServerBodyLimitedClient(HttpTransportVersion serverTransportVersion)
    {
        var server = ServerFactory.Create(
            services => services
                .AddRouting()
                .AddGraphQLServer()
                .AddQueryType(d => d.Field("greeting").Type<StringType>().Resolve("Hello"))
                .AddHttpResponseFormatter(
                    new HttpResponseFormatterOptions
                    {
                        HttpTransportVersion = serverTransportVersion
                    }),
            app => app
                .Use(
                    next => context =>
                    {
                        context.Request.Body = new BodyTooLargeStream();
                        return next(context);
                    })
                .UseRouting()
                .UseEndpoints(
                    endpoints => endpoints
                        .MapGraphQL()
                        .WithOptions(o => o.EnableQueryRequests = true)));

        return server.CreateClient();
    }

    private HttpClient GetFormLimitedClient(
        HttpTransportVersion serverTransportVersion,
        Action<FormOptions> configureFormOptions)
    {
        var server = ServerFactory.Create(
            services =>
            {
                services.Configure(configureFormOptions);
                services
                    .AddRouting()
                    .AddGraphQLServer()
                    .AddQueryType(d => d.Field("greeting").Type<StringType>().Resolve("Hello"))
                    .AddHttpResponseFormatter(
                        new HttpResponseFormatterOptions
                        {
                            HttpTransportVersion = serverTransportVersion
                        });
            },
            app => app
                .UseRouting()
                .UseEndpoints(endpoints => endpoints.MapGraphQL()));

        return server.CreateClient();
    }

    private HttpClient GetToolClient(
        HttpTransportVersion serverTransportVersion,
        bool enableGetRequests)
    {
        var server = CreateStarWarsServer(
            configureServices: s => s.AddGraphQLServer().AddHttpResponseFormatter(
                new HttpResponseFormatterOptions
                {
                    HttpTransportVersion = serverTransportVersion
                }),
            configureConventions: b => b.WithOptions(o =>
            {
                o.EnableGetRequests = enableGetRequests;
                o.Tool.Enable = true;
            }));

        return server.CreateClient();
    }

    private static void AddAcceptHeader(HttpRequestMessage request, string? acceptHeader)
    {
        if (acceptHeader != null)
        {
            request.Headers.Add(HeaderNames.Accept, acceptHeader);
        }
    }

    private static string? GetAcceptQuery(HttpResponseMessage response)
        => response.Headers.TryGetValues("Accept-Query", out var values)
            ? string.Join(", ", values)
            : null;

    private sealed class BodyTooLargeStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
            => throw CreateException();

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
            => ValueTask.FromException<int>(CreateException());

        public override long Seek(long offset, SeekOrigin origin)
            => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
            => throw new NotSupportedException();

        private static BadHttpRequestException CreateException()
            => new("Request body too large.", StatusCodes.Status413PayloadTooLarge);
    }

    private sealed class MethodNotAllowedResponseFormatter : DefaultHttpResponseFormatter
    {
        protected override HttpStatusCode OnDetermineStatusCode(
            Execution.OperationResult result,
            FormatInfo format,
            HttpStatusCode? proposedStatusCode)
            => MethodNotAllowed;
    }
}
