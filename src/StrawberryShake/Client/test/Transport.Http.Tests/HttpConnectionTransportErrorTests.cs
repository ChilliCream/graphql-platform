using System.Net;
using System.Text;
using System.Text.Json;

namespace StrawberryShake.Transport.Http;

public sealed class HttpConnectionTransportErrorTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("<html><body>unavailable</body></html>", "text/html")]
    public async Task ExecuteAsync_Should_ExposeHttpStatus_When_ServiceUnavailable(
        string? body,
        string? mediaType)
    {
        // arrange
        var handler = new ServiceUnavailableHandler(body, mediaType);
        var client = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost:5000/graphql")
        };
        var document = new MockDocument("query Test { __typename }");
        var request = new OperationRequest("Test", document);
        var connection = new HttpConnection(() => client);
        var builder = new TestOperationResultBuilder();

        // act
        var responses = new List<Response<JsonDocument>>();
        await foreach (var item in connection.ExecuteAsync(request))
        {
            responses.Add(item);
        }

        var result = builder.Build(Assert.Single(responses));

        // assert
        var error = Assert.Single(result.Errors);
        var exception = Assert.IsType<HttpRequestException>(error.Exception);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, exception.StatusCode);
    }

    private sealed class ServiceUnavailableHandler(string? body, string? mediaType)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (body is not null)
            {
                response.Content = new StringContent(body, Encoding.UTF8, mediaType);
            }

            return Task.FromResult(response);
        }
    }

    private sealed class MockDocument : IDocument
    {
        private readonly byte[] _query;

        public MockDocument(string query)
        {
            _query = Encoding.UTF8.GetBytes(query);
        }

        public OperationKind Kind => OperationKind.Query;

        public ReadOnlySpan<byte> Body => _query;

        public DocumentHash Hash { get; } = new("MD5", "ABC");
    }

    private sealed class TestResultData;

    private sealed class TestResultDataInfo : IOperationResultDataInfo
    {
        public IReadOnlyCollection<EntityId> EntityIds { get; } = ArraySegment<EntityId>.Empty;

        public ulong Version => 0;

        public IOperationResultDataInfo WithVersion(ulong version) => this;
    }

    private sealed class TestResultDataFactory : IOperationResultDataFactory<TestResultData>
    {
        public Type ResultType => typeof(TestResultData);

        public TestResultData Create(
            IOperationResultDataInfo dataInfo,
            IEntityStoreSnapshot? snapshot = null)
            => new();

        object IOperationResultDataFactory.Create(
            IOperationResultDataInfo dataInfo,
            IEntityStoreSnapshot? snapshot)
            => Create(dataInfo, snapshot);
    }

    private sealed class TestOperationResultBuilder : OperationResultBuilder<TestResultData>
    {
        protected override IOperationResultDataFactory<TestResultData> ResultDataFactory { get; }
            = new TestResultDataFactory();

        protected override IOperationResultDataInfo BuildData(JsonElement obj)
            => new TestResultDataInfo();
    }
}
