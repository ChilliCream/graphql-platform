using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using HotChocolate.AspNetCore.Tests.Utilities;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using HotChocolate.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.AspNetCore;

public sealed class ResponseContentLengthTests(TestServerFactory serverFactory)
    : ServerTestBase(serverFactory)
{
    private readonly ResultGate _gate = new();

    [Theory]
    [InlineData("application/graphql-response+json")]
    [InlineData("application/json")]
    public async Task Post_Should_SendContentLength_When_ResultIsSingleJson(string accept)
    {
        // arrange
        using var server = CreateServer();
        var client = server.CreateClient();
        using var request = CreateRequest("""{ "query": "{ greeting }" }""", accept);

        // act
        using var response = await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            TestContext.Current.CancellationToken);
        var contentLength = response.Content.Headers.ContentLength;
        var body = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(body.Length, contentLength);
        Encoding.UTF8.GetString(body).MatchInlineSnapshot(
            """
            {"data":{"greeting":"hello"}}
            """);
    }

    [Theory]
    [InlineData("""{ "query": "{ greeting ... @defer { items(count: 2) } }" }""", "multipart/mixed")]
    [InlineData("""{ "query": "{ greeting ... @defer { items(count: 2) } }" }""", "text/event-stream")]
    [InlineData("""{ "query": "{ greeting ... @defer { items(count: 2) } }" }""", "application/jsonl")]
    [InlineData("""{ "query": "{ greeting }" }""", "multipart/mixed")]
    [InlineData("""{ "query": "{ greeting }" }""", "text/event-stream")]
    [InlineData("""[{ "query": "{ greeting }" }, { "query": "{ greeting }" }]""", "multipart/mixed")]
    [InlineData("""[{ "query": "{ greeting }" }, { "query": "{ greeting }" }]""", "text/event-stream")]
    public async Task Post_Should_OmitContentLength_When_ResultIsNotSingleJson(
        string requestBody,
        string accept)
    {
        // arrange
        using var server = CreateServer();
        var client = server.CreateClient();
        using var request = CreateRequest(requestBody, accept);

        // act
        using var response = await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            TestContext.Current.CancellationToken);
        var contentLength = response.Content.Headers.ContentLength;
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Null(contentLength);
        Assert.Contains("\"greeting\":\"hello\"", body);
    }

    [Theory]
    [InlineData("application/jsonl")]
    [InlineData("application/graphql-response+jsonl")]
    public async Task Post_Should_SendContentLength_When_RequestBatchIsComplete(string accept)
    {
        // arrange
        using var server = CreateServer();
        var client = server.CreateClient();
        using var request = CreateRequest(
            """[{ "query": "{ greeting }" }, { "query": "{ items(count: 2) }" }]""",
            accept);

        // act
        using var response = await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            TestContext.Current.CancellationToken);
        var contentLength = response.Content.Headers.ContentLength;
        var body = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(body.Length, contentLength);
        Assert.Equal(
            "{\"requestIndex\":0,\"data\":{\"greeting\":\"hello\"}}\n"
            + "{\"requestIndex\":1,\"data\":{\"items\":[\"item-0\",\"item-1\"]}}\n",
            Encoding.UTF8.GetString(body));
    }

    [Fact]
    public async Task Post_Should_SendContentLength_When_VariableBatchIsComplete()
    {
        // arrange
        using var server = CreateServer();
        var client = server.CreateClient();
        using var request = CreateRequest(
            """
            {
                "query": "query($count: Int!) { items(count: $count) }",
                "variables": [{ "count": 1 }, { "count": 2 }]
            }
            """,
            "application/jsonl");

        // act
        using var response = await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            TestContext.Current.CancellationToken);
        var contentLength = response.Content.Headers.ContentLength;
        var body = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(body.Length, contentLength);
        Assert.Equal(
            "{\"variableIndex\":0,\"data\":{\"items\":[\"item-0\"]}}\n"
            + "{\"variableIndex\":1,\"data\":{\"items\":[\"item-0\",\"item-1\"]}}\n",
            Encoding.UTF8.GetString(body));
    }

    [Fact]
    public async Task Post_Should_OmitContentLength_When_BatchIsNotCompleteAtFirstFlush()
    {
        // arrange
        using var server = CreateServer();
        var client = server.CreateClient();
        using var request = CreateRequest(
            """[{ "query": "{ greeting }" }, { "query": "{ gated }" }]""",
            "application/jsonl");

        // act
        // the headers arrive with the first result while the second one waits for the gate
        using var response = await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            TestContext.Current.CancellationToken);
        var contentLength = response.Content.Headers.ContentLength;
        _gate.Open();
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Null(contentLength);
        Assert.Equal(
            "{\"requestIndex\":0,\"data\":{\"greeting\":\"hello\"}}\n"
            + "{\"requestIndex\":1,\"data\":{\"gated\":\"open\"}}\n",
            body);
    }

    [Fact]
    public async Task Post_Should_OmitContentLength_When_FirstResultOfBatchReachesFirstRunThreshold()
    {
        // arrange
        using var server = CreateServer();
        var client = server.CreateClient();
        // each result is larger than the threshold of the first run
        using var request = CreateRequest(
            """[{ "query": "{ items(count: 20000) }" }, { "query": "{ items(count: 20000) }" }]""",
            "application/jsonl");
        var items = CreateItemsBody(20000);

        // act
        using var response = await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            TestContext.Current.CancellationToken);
        var contentLength = response.Content.Headers.ContentLength;
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Null(contentLength);
        Assert.Equal(
            "{\"requestIndex\":0," + items[1..] + "\n{\"requestIndex\":1," + items[1..] + "\n",
            body);
    }

    [Fact]
    public async Task Post_Should_OmitContentLength_When_KeepAliveIsSentBeforeFirstResultOfBatch()
    {
        // arrange
        using var server = CreateServer();
        var client = server.CreateClient();
        // no result of the batch is ready before the gate opens
        using var request = CreateRequest(
            """[{ "query": "{ gated }" }, { "query": "{ gated }" }]""",
            "application/jsonl");
        string[] expectedLines =
        [
            "",
            "{\"requestIndex\":0,\"data\":{\"gated\":\"open\"}}",
            "{\"requestIndex\":1,\"data\":{\"gated\":\"open\"}}"
        ];

        // act
        // the headers arrive with the keep-alive message that the formatter writes after 12 s
        using var response = await client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        var contentLength = response.Content.Headers.ContentLength;
        _gate.Open();
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var lines = body.Split('\n');
        // the two results complete in any order, so the lines after the keep-alive message are sorted
        var linesAfterKeepAlive = lines[1..].Order(StringComparer.Ordinal).ToArray();

        // assert
        Assert.Null(contentLength);
        Assert.Equal(" ", lines[0]);
        Assert.Equal(expectedLines, linesAfterKeepAlive);
    }

    [Fact]
    public async Task Post_Should_SendHeadersBeforeFirstEvent_When_ResultIsSubscription()
    {
        // arrange
        using var server = CreateServer();
        var client = server.CreateClient();
        // the subscription never yields an event
        using var request = CreateRequest("""{ "query": "subscription { onEvent }" }""", "application/jsonl");

        // act
        using var response = await client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(response.Content.Headers.ContentLength);
        Assert.Equal("application/jsonl; charset=utf-8", response.Content.Headers.ContentType?.ToString());
    }

    [Fact]
    public async Task Post_Should_SendCompleteBody_When_MiddlewareReplacesResponseBody()
    {
        // arrange
        using var server = CreateServer(
            configurePipeline: app => app.Use(
                async (context, next) =>
                {
                    var original = context.Response.Body;
                    await using var buffer = new MemoryStream();
                    context.Response.Body = buffer;

                    try
                    {
                        await next(context);
                    }
                    finally
                    {
                        context.Response.Body = original;
                    }

                    buffer.Position = 0;
                    await buffer.CopyToAsync(original, context.RequestAborted);
                }));
        var client = server.CreateClient();
        using var request = CreateRequest(
            """{ "query": "{ items(count: 100000) }" }""",
            "application/graphql-response+json");

        // act
        using var response = await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            TestContext.Current.CancellationToken);
        var contentLength = response.Content.Headers.ContentLength;
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(CreateItemsBody(100000), body);
        Assert.Equal(Encoding.UTF8.GetByteCount(body), contentLength);
    }

    [Theory]
    [InlineData("""{ "query": "{ greeting }" }""", "application/graphql-response+json")]
    [InlineData("""[{ "query": "{ greeting }" }, { "query": "{ greeting }" }]""", "application/jsonl")]
    public async Task Post_Should_AbortRequest_When_FormattingFails(string requestBody, string accept)
    {
        // arrange
        using var server = CreateServer(
            configureExecutor: builder => builder.UseRequest(
                next => async context =>
                {
                    await next(context);

                    if (context.Result is OperationResult result)
                    {
                        result.Extensions = result.Extensions.SetItem("broken", new UnformattableValue());
                    }
                },
                key: "BreakResult",
                after: WellKnownRequestMiddleware.ExceptionMiddleware));
        var client = server.CreateClient();
        using var request = CreateRequest(requestBody, accept);

        // act
        var exception = await Assert.ThrowsAnyAsync<Exception>(
            () => client.SendAsync(request, TestContext.Current.CancellationToken));

        // assert
        Assert.Equal("The application aborted the request.", exception.Message);
    }

    private static string CreateItemsBody(int count)
    {
        var body = new StringBuilder("{\"data\":{\"items\":[");

        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                body.Append(',');
            }

            body.Append("\"item-").Append(i).Append('"');
        }

        return body.Append("]}}").ToString();
    }

    private static HttpRequestMessage CreateRequest(string body, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/graphql")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Accept", accept);
        return request;
    }

    private TestServer CreateServer(
        Action<IApplicationBuilder>? configurePipeline = null,
        Action<IRequestExecutorBuilder>? configureExecutor = null)
        => ServerFactory.Create(
            services =>
            {
                var builder = services
                    .AddSingleton(_gate)
                    .AddRouting()
                    .AddGraphQLServer()
                    .AddQueryType<Query>()
                    .AddSubscriptionType<Subscription>()
                    .ModifyOptions(o => o.EnableDefer = true)
                    .ModifyServerOptions(o => o.Batching = AllowedBatching.All);
                configureExecutor?.Invoke(builder);
            },
            app =>
            {
                configurePipeline?.Invoke(app);
                app.UseRouting().UseEndpoints(endpoints => endpoints.MapGraphQL());
            });

    public sealed class Query
    {
        public string Greeting => "hello";

        public IEnumerable<string> GetItems(int count)
            => Enumerable.Range(0, count).Select(i => $"item-{i}");

        public async Task<string> GetGatedAsync([Service] ResultGate gate)
        {
            await gate.Opened;
            return "open";
        }
    }

    public sealed class Subscription
    {
        [Subscribe(With = nameof(WaitForEventsAsync))]
        public string OnEvent([EventMessage] string message) => message;

        public async IAsyncEnumerable<string> WaitForEventsAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            yield break;
        }
    }

    /// <summary>
    /// A gate that the resolver of <c>gated</c> waits for.
    /// </summary>
    public sealed class ResultGate
    {
        private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Opened => _opened.Task;

        public void Open() => _opened.TrySetResult();
    }

    private sealed class UnformattableValue
    {
        public override string ToString() => throw new InvalidOperationException("boom");
    }
}
