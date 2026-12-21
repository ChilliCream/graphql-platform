using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using HotChocolate.Buffers;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Transport.Http;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Execution.Clients;

public sealed class HttpSourceSchemaClientTests : SourceSchemaClientTestBase
{
    [Fact]
    public async Task ExecuteBatchAsync_Should_SendFile_When_UploadBatchHasOneOperation()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        var handler = new RecordingHandler();
        await using var client = new HttpSourceSchemaClient(
            new DefaultGraphQLHttpClient(new HttpClient(handler), disposeInnerClient: true),
            new HttpSourceSchemaClientConfiguration("A", new Uri("http://localhost:5000/graphql")));
        using var memory = new ChunkedArrayWriter();
        var context = fixture.CreateContext();
        context.RequestContext.Features.Set<IFileLookup>(
            new SingleFileLookup(new TextFile("test.txt", "abc")));
        var requests = ImmutableArray.Create(CreateUploadRequest(fixture.RootNode, memory));

        // act
        await foreach (var batchResult in client.ExecuteBatchAsync(
            context,
            requests,
            TestContext.Current.CancellationToken))
        {
            batchResult.Result.Dispose();
        }

        // assert
        handler.Parts.MatchInlineSnapshots(
        [
            """operations: {"query":"query { field }","variables":{"file":null}}""",
            """map: {"0":["variables.file"]}""",
            "0: abc"
        ]);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_ReturnStartedSubscription_When_ResponseIsEventStream()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        var content = new EventStreamContent();
        var handler = new ResponseHandler(CreateResponse(HttpStatusCode.OK, content));
        await using var client = CreateClient(handler);
        var context = fixture.CreateContext();
        var request = CreateSubscriptionRequest(fixture.RootNode);

        // act
        await using var subscription = await client.StartSubscriptionAsync(
            context,
            request,
            TestContext.Current.CancellationToken);
        var sendCountAfterStart = handler.SendCount;
        await content.CompleteAsync(
            """
            event: next
            data: {"data":{"field":"a"}}

            event: complete


            """);

        var events = new List<string>();

        await foreach (var result in subscription.ReadEventsAsync(
            TestContext.Current.CancellationToken))
        {
            events.Add(result.Data.GetRawText());
            result.Dispose();
        }

        // assert
        Assert.Equal(1, sendCountAfterStart);
        events.MatchInlineSnapshots(
        [
            """{"field":"a"}"""
        ]);
    }

    [Fact]
    public async Task ReadEventsAsync_Should_StreamEvents_When_StartTokenIsCancelledAfterStart()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        var content = new EventStreamContent();
        await using var client = CreateClient(
            new ResponseHandler(CreateResponse(HttpStatusCode.OK, content)));
        var context = fixture.CreateContext();
        var request = CreateSubscriptionRequest(fixture.RootNode);
        using var startCts = new CancellationTokenSource();
        await using var subscription = await client.StartSubscriptionAsync(
            context,
            request,
            startCts.Token);
        await startCts.CancelAsync();
        await content.CompleteAsync(
            """
            event: next
            data: {"data":{"field":"a"}}

            event: complete


            """);

        // act
        var events = new List<string>();

        await foreach (var result in subscription.ReadEventsAsync(
            TestContext.Current.CancellationToken))
        {
            events.Add(result.Data.GetRawText());
            result.Dispose();
        }

        // assert
        events.MatchInlineSnapshots(
        [
            """{"field":"a"}"""
        ]);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_ThrowGraphQLException_When_ResponseIsGraphQLErrorResult()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        var content = new RecordingStringContent(
            """
            {
              "errors": [
                {
                  "message": "Subscribe rejected",
                  "path": ["onFail"],
                  "locations": [{ "line": 1, "column": 16 }],
                  "extensions": { "code": "REJECTED", "retryAfter": 5 }
                }
              ]
            }
            """,
            "application/graphql-response+json");
        await using var client = CreateClient(
            new ResponseHandler(CreateResponse(HttpStatusCode.BadRequest, content)));
        var context = fixture.CreateContext();
        var request = CreateSubscriptionRequest(fixture.RootNode);

        // act
        var exception = await Assert.ThrowsAsync<GraphQLException>(
            async () => await client.StartSubscriptionAsync(
                context,
                request,
                TestContext.Current.CancellationToken));

        // assert
        exception.Errors.MatchInlineSnapshot(
            """
            "errors": [
              {
                "message": "Subscribe rejected",
                "extensions": {
                  "code": "REJECTED",
                  "retryAfter": 5
                }
              }
            ]
            """);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_Throw_When_ResponseIsExecutionResultWithoutStream()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        var content = new RecordingStringContent(
            """{"data":null,"errors":[{"message":"x"}]}""",
            "application/json");
        await using var client = CreateClient(
            new ResponseHandler(CreateResponse(HttpStatusCode.OK, content)));
        var context = fixture.CreateContext();
        var request = CreateSubscriptionRequest(fixture.RootNode);

        // act
        var exception = await Record.ExceptionAsync(
            async () => await client.StartSubscriptionAsync(
                context,
                request,
                TestContext.Current.CancellationToken));

        // assert
        var streamException = Assert.IsType<GraphQLHttpStreamException>(exception);
        Assert.Equal(
            "A subscription requires a streaming response (Server-Sent Events or JSON Lines).",
            streamException.Message);
        Assert.True(content.IsDisposed);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_ThrowHttpRequestException_When_StatusIsServerErrorWithoutGraphQLBody()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        var content = new RecordingStringContent("Bad Gateway", "text/plain");
        await using var client = CreateClient(
            new ResponseHandler(CreateResponse(HttpStatusCode.BadGateway, content)));
        var context = fixture.CreateContext();
        var request = CreateSubscriptionRequest(fixture.RootNode);

        // act
        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            async () => await client.StartSubscriptionAsync(
                context,
                request,
                TestContext.Current.CancellationToken));

        // assert
        Assert.Equal(HttpStatusCode.BadGateway, exception.StatusCode);
        Assert.True(content.IsDisposed);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_ThrowGraphQLException_When_JsonResponseWithErrorStatusHasErrors()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        var content = new RecordingStringContent(
            """{"errors":[{"message":"Subscribe rejected"}]}""",
            "application/json");
        await using var client = CreateClient(
            new ResponseHandler(CreateResponse(HttpStatusCode.BadRequest, content)));
        var context = fixture.CreateContext();
        var request = CreateSubscriptionRequest(fixture.RootNode);

        // act
        var exception = await Assert.ThrowsAsync<GraphQLException>(
            async () => await client.StartSubscriptionAsync(
                context,
                request,
                TestContext.Current.CancellationToken));

        // assert
        var error = Assert.Single(exception.Errors);
        Assert.Equal("Subscribe rejected", error.Message);
        Assert.True(content.IsDisposed);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_Throw_When_GraphQLResponseHasErrorsAndData()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        var content = new RecordingStringContent(
            """{"data":null,"errors":[{"message":"x"}]}""",
            "application/graphql-response+json");
        await using var client = CreateClient(
            new ResponseHandler(CreateResponse(HttpStatusCode.OK, content)));
        var context = fixture.CreateContext();
        var request = CreateSubscriptionRequest(fixture.RootNode);

        // act
        var exception = await Record.ExceptionAsync(
            async () => await client.StartSubscriptionAsync(
                context,
                request,
                TestContext.Current.CancellationToken));

        // assert
        var streamException = Assert.IsType<GraphQLHttpStreamException>(exception);
        Assert.Equal(
            "A subscription requires a streaming response (Server-Sent Events or JSON Lines).",
            streamException.Message);
        Assert.True(content.IsDisposed);
    }

    [Theory]
    [InlineData("application/graphql-response+json", "not json")]
    [InlineData("application/json", """{"message":"Bad Gateway"}""")]
    [InlineData("application/json", """{"data":{"field":"a"}}""")]
    public async Task StartSubscriptionAsync_Should_ThrowHttpRequestException_When_ErrorStatusBodyIsNotGraphQL(
        string mediaType,
        string body)
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        var content = new RecordingStringContent(body, mediaType);
        await using var client = CreateClient(
            new ResponseHandler(CreateResponse(HttpStatusCode.BadGateway, content)));
        var context = fixture.CreateContext();
        var request = CreateSubscriptionRequest(fixture.RootNode);

        // act
        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            async () => await client.StartSubscriptionAsync(
                context,
                request,
                TestContext.Current.CancellationToken));

        // assert
        Assert.Equal(HttpStatusCode.BadGateway, exception.StatusCode);
        Assert.True(content.IsDisposed);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_ThrowHttpRequestException_When_EventStreamStatusIsNotSuccess()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        var content = new EventStreamContent();
        await using var client = CreateClient(
            new ResponseHandler(CreateResponse(HttpStatusCode.ServiceUnavailable, content)));
        var context = fixture.CreateContext();
        var request = CreateSubscriptionRequest(fixture.RootNode);

        // act
        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            async () => await client.StartSubscriptionAsync(
                context,
                request,
                TestContext.Current.CancellationToken));

        // assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, exception.StatusCode);
        Assert.True(content.IsDisposed);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_PropagateException_When_TransportFails()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var client = CreateClient(
            new FailingHandler(new HttpRequestException("Connection refused")));
        var context = fixture.CreateContext();
        var request = CreateSubscriptionRequest(fixture.RootNode);

        // act
        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            async () => await client.StartSubscriptionAsync(
                context,
                request,
                TestContext.Current.CancellationToken));

        // assert
        Assert.Equal("Connection refused", exception.Message);
    }

    [Fact]
    public async Task ReadEventsAsync_Should_UseMemorySourceActiveAtFirstRead_When_SourceChangesAfterStart()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        var content = new EventStreamContent();
        await using var client = CreateClient(
            new ResponseHandler(CreateResponse(HttpStatusCode.OK, content)));
        var context = fixture.CreateContext();
        var request = CreateSubscriptionRequest(fixture.RootNode);
        var sourceAtStart = new CountingArenaSource();
        var sourceAtEnumeration = new CountingArenaSource();
        context.SetActiveEventArenaSource(sourceAtStart);
        await using var subscription = await client.StartSubscriptionAsync(
            context,
            request,
            TestContext.Current.CancellationToken);
        context.SetActiveEventArenaSource(sourceAtEnumeration);
        await content.CompleteAsync(
            """
            event: next
            data: {"data":{"field":"a"}}

            event: complete


            """);

        // act
        await foreach (var result in subscription.ReadEventsAsync(
            TestContext.Current.CancellationToken))
        {
            result.Dispose();
        }

        // assert
        Assert.Equal(0, sourceAtStart.Count);
        Assert.Equal(1, sourceAtEnumeration.Count);
    }

    [Fact]
    public async Task DisposeAsync_Should_DisposeResponse_When_SubscriptionWasNeverRead()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        var content = new EventStreamContent();
        await using var client = CreateClient(
            new ResponseHandler(CreateResponse(HttpStatusCode.OK, content)));
        var context = fixture.CreateContext();
        var request = CreateSubscriptionRequest(fixture.RootNode);
        var subscription = await client.StartSubscriptionAsync(
            context,
            request,
            TestContext.Current.CancellationToken);
        var disposedBeforeDispose = content.IsDisposed;

        // act
        await subscription.DisposeAsync();

        // assert
        Assert.False(disposedBeforeDispose);
        Assert.True(content.IsDisposed);
    }

    [Fact]
    public async Task DisposeAsync_Should_DisposeResponse_When_SubscriptionWasRead()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        var content = new EventStreamContent();
        await using var client = CreateClient(
            new ResponseHandler(CreateResponse(HttpStatusCode.OK, content)));
        var context = fixture.CreateContext();
        var request = CreateSubscriptionRequest(fixture.RootNode);
        await content.CompleteAsync(
            """
            event: next
            data: {"data":{"field":"a"}}

            event: complete


            """);
        var subscription = await client.StartSubscriptionAsync(
            context,
            request,
            TestContext.Current.CancellationToken);

        await foreach (var result in subscription.ReadEventsAsync(
            TestContext.Current.CancellationToken))
        {
            result.Dispose();
        }

        // act
        await subscription.DisposeAsync();

        // assert
        Assert.True(content.IsDisposed);
    }

    private static HttpSourceSchemaClient CreateClient(HttpMessageHandler handler)
        => new(
            new DefaultGraphQLHttpClient(new HttpClient(handler), disposeInnerClient: true),
            new HttpSourceSchemaClientConfiguration("A", new Uri("http://localhost:5000/graphql")));

    private static HttpResponseMessage CreateResponse(
        HttpStatusCode statusCode,
        HttpContent content)
        => new(statusCode) { Content = content };

    private static SourceSchemaClientRequest CreateSubscriptionRequest(ExecutionNode node)
    {
        var sourceText = "subscription { onFail }"u8.ToArray();

        return new SourceSchemaClientRequest
        {
            Node = node,
            SchemaName = "A",
            OperationType = OperationType.Subscription,
            OperationSourceText = new OperationSourceText(
                "Op",
                OperationType.Subscription,
                sourceText,
                OperationSourceTextHash.Compute(sourceText)),
            OperationDocument = Utf8GraphQLOperationParser.Parse(sourceText)
        };
    }

    private static SourceSchemaClientRequest CreateUploadRequest(
        ExecutionNode node,
        ChunkedArrayWriter memory)
    {
        var sourceText = "query { field }"u8.ToArray();
        var variables = """{"file":"$.file(0)"}"""u8;
        var start = memory.Position;
        variables.CopyTo(memory.GetSpan(variables.Length));
        memory.Advance(variables.Length);
        var values = JsonSegment.Create(memory.GetSequence(start, memory.Position - start));

        return new SourceSchemaClientRequest
        {
            Node = node,
            SchemaName = "A",
            OperationType = OperationType.Query,
            OperationSourceText = new OperationSourceText(
                "Op",
                OperationType.Query,
                sourceText,
                OperationSourceTextHash.Compute(sourceText)),
            OperationDocument = Utf8GraphQLOperationParser.Parse(sourceText),
            Variables = [new VariableValues(new CompactPath([1, ~0]), values)],
            RequiresFileUpload = true
        };
    }

    private sealed class ResponseHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        public int SendCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            SendCount++;
            return Task.FromResult(response);
        }
    }

    private sealed class FailingHandler(Exception exception) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
            => throw exception;
    }

    private sealed class CountingArenaSource : IMemoryArenaSource
    {
        public int Count { get; private set; }

        public IMemoryArena GetNextArena()
        {
            Count++;
            return new MemoryArena();
        }
    }

    private sealed class RecordingStringContent(string content, string mediaType)
        : StringContent(content, Encoding.UTF8, mediaType)
    {
        public bool IsDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class EventStreamContent : HttpContent
    {
        private readonly Pipe _pipe = new();

        public EventStreamContent()
        {
            Headers.ContentType =
                new MediaTypeHeaderValue("text/event-stream") { CharSet = "utf-8" };
        }

        public bool IsDisposed { get; private set; }

        public async Task CompleteAsync(string text)
        {
            await _pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(text));
            await _pipe.Writer.CompleteAsync();
        }

        protected override Task<Stream> CreateContentReadStreamAsync()
            => Task.FromResult(_pipe.Reader.AsStream());

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => _pipe.Reader.AsStream().CopyToAsync(stream);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<string> Parts { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Content is MultipartFormDataContent form)
            {
                foreach (var part in form)
                {
                    var name = part.Headers.ContentDisposition?.Name?.Trim('"');
                    var content = await part.ReadAsStringAsync(cancellationToken);
                    Parts.Add($"{name}: {content}");
                }
            }
            else if (request.Content is not null)
            {
                var content = await request.Content.ReadAsStringAsync(cancellationToken);
                Parts.Add($"body: {content}");
            }

            var responseContent = new StringContent("""{"data":{"field":"a"}}""");
            responseContent.Headers.ContentType =
                new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = responseContent };
        }
    }

    private sealed class SingleFileLookup(IFile file) : IFileLookup
    {
        public bool TryGetFile(string name, [NotNullWhen(true)] out IFile? result)
        {
            result = name == "0" ? file : null;
            return result is not null;
        }
    }

    private sealed class TextFile(string name, string content) : IFile
    {
        public string Name => name;

        public long? Length => Encoding.UTF8.GetByteCount(content);

        public string? ContentType => "text/plain";

        public async Task CopyToAsync(Stream target, CancellationToken cancellationToken = default)
        {
            await using var stream = OpenReadStream();
            await stream.CopyToAsync(target, cancellationToken);
        }

        public Stream OpenReadStream() => new MemoryStream(Encoding.UTF8.GetBytes(content));
    }
}
