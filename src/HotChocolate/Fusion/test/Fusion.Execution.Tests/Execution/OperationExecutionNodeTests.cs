using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Fusion.Configuration;
using HotChocolate.Fusion.Diagnostics;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion.Execution;

public sealed class OperationExecutionNodeTests : FusionTestBase
{
    [Fact]
    public async Task ExecuteAsync_Should_Succeed_When_SourceSchemaReturnsNoResults()
    {
        // arrange
        var client = new EmptyQueryClient();
        var executor = await CreateExecutorAsync(client, SupportedOperationType.Query);
        var request = CreateQueryRequest();

        // act
        await using var result = await executor.ExecuteAsync(
            request,
            TestContext.Current.CancellationToken);

        // assert
        var operationResult = result.ExpectOperationResult();
        Assert.True(operationResult.Data.HasValue);

        if (operationResult.Errors is { } errors)
        {
            Assert.Empty(errors);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ExecuteAsync_Should_DisposeUnmergedResults_When_SourceStreamIsCanceled(
        int resultCount)
    {
        // arrange
        using var arena = new MemoryArena();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        var client = new YieldThenCancelQueryClient(arena, cancellation, resultCount);
        var executor = await CreateExecutorAsync(client, SupportedOperationType.Query);
        var request = CreateQueryRequest();

        // act
        await using var result = await executor.ExecuteAsync(request, cancellation.Token);
        var documentExceptions = client.Documents.Select(document =>
            Record.Exception(() => document.Root.GetProperty("data"))?.GetType().Name);

        // assert
        Assert.Equal(
            Enumerable.Repeat(nameof(ObjectDisposedException), resultCount),
            documentExceptions);
        Assert.True(client.EnumeratorDisposed);
        Assert.Equal(
            ErrorCodes.Execution.Canceled,
            result.ExpectOperationResult().Errors!.Single().Extensions!["code"]);
    }

    [Fact]
    public async Task MoveNextAsync_Should_DisposeEventArena_When_EventFailsAfterArenaMinted()
    {
        // arrange
        var client = new ThrowingSubscriptionClient();
        var executor = await CreateExecutorAsync(client);
        var request = CreateSubscriptionRequest();

        // act
        await using var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);
        var stream = result.ExpectResponseStream();
        await using var enumerator = stream
            .ReadResultsAsync()
            .GetAsyncEnumerator(TestContext.Current.CancellationToken);

        var hasResult = await enumerator.MoveNextAsync();
        Assert.True(hasResult);
        var errorResult = enumerator.Current;
        var mintedArena = client.MintedArenas.Single();
        var hasNextResult = await enumerator.MoveNextAsync();

        // assert
        try
        {
            // the failure surfaces as one terminal error result and then the stream ends;
            // the arena minted during the failed iteration was never bound, so the enumerator owns and releases it
            var arena = (MemoryArena)mintedArena;
            var exception = errorResult.Errors?.Single().Exception;

            Snapshot.Create()
                .Add(errorResult.ToJson(), "Terminal Error Result", MarkdownLanguages.Json)
                .Add(
                    new
                    {
                        ExceptionType = exception?.GetType().Name,
                        ExceptionMessage = exception?.Message,
                        StreamEnded = !hasNextResult,
                        ArenaRentExceptionType = Record.Exception(() => arena.Rent(1))?.GetType().Name,
                        ArenaRentedPageCount = arena.RentedPageCount
                    },
                    "Stream And Arena State")
                .MatchMarkdownSnapshot();
        }
        finally
        {
            await errorResult.DisposeAsync();
        }
    }

    [Fact]
    public async Task MoveNextAsync_Should_NotDisposePriorEventArena_When_NextEventFailsBeforeArenaMinted()
    {
        // arrange
        var client = new YieldThenThrowBeforeMintingSubscriptionClient();
        var executor = await CreateExecutorAsync(client);
        var request = CreateSubscriptionRequest();

        // act
        await using var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);
        var stream = result.ExpectResponseStream();
        await using var enumerator = stream
            .ReadResultsAsync()
            .GetAsyncEnumerator(TestContext.Current.CancellationToken);

        var hasFirstResult = await enumerator.MoveNextAsync();
        Assert.True(hasFirstResult);
        var firstResult = enumerator.Current;
        var mintedArena = client.MintedArenas.Single();
        var hasSecondResult = await enumerator.MoveNextAsync();
        Assert.True(hasSecondResult);
        var secondResult = enumerator.Current;
        var hasThirdResult = await enumerator.MoveNextAsync();

        // assert
        try
        {
            // the delivered event arrives, then one terminal error result, then the stream ends;
            // the arena bound to the delivered event is still owned by that result
            var firstArena = (MemoryArena)mintedArena;
            var exception = secondResult.Errors?.Single().Exception;

            Snapshot.Create()
                .Add(secondResult.ToJson(), "Terminal Error Result", MarkdownLanguages.Json)
                .Add(
                    new
                    {
                        ExceptionType = exception?.GetType().Name,
                        ExceptionMessage = exception?.Message,
                        StreamEnded = !hasThirdResult,
                        FirstEventArenaDisposed = firstArena.IsDisposed
                    },
                    "Stream And Arena State")
                .MatchMarkdownSnapshot();
        }
        finally
        {
            await firstResult.DisposeAsync();
            await secondResult.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"errors":[]}""")]
    public async Task MoveNextAsync_Should_KeepResultHandling_When_EventHasNeitherDataNorErrors(
        string payload)
    {
        // arrange
        var client = new SingleEventSubscriptionClient(payload);
        var executor = await CreateExecutorAsync(client);
        var request = CreateSubscriptionRequest();

        // act
        await using var result = await executor.ExecuteAsync(
            request,
            TestContext.Current.CancellationToken);
        var stream = result.ExpectResponseStream();
        var results = new List<string>();

        await foreach (var item in stream
            .ReadResultsAsync()
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            results.Add(item.ToJson());
            await item.DisposeAsync();
        }

        // assert
        results.MatchInlineSnapshots(
            [
                """
                {
                  "errors": [
                    {
                      "message": "Unexpected Execution Error",
                      "path": [
                        "onMessage"
                      ]
                    }
                  ],
                  "data": {
                    "onMessage": null
                  }
                }
                """
            ]);
    }

    [Fact]
    public async Task SubscribeAsync_Should_ReturnStartError_When_ClientScopeDisposalFails()
    {
        // arrange
        var listener = new RequestErrorListener();
        var executor = await CreateExecutorAsync(
            new RejectingSubscriptionClient(),
            listener: listener);
        var request = CreateSubscriptionRequest();

        // act
        await using var result = await executor.ExecuteAsync(
            request,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(ExecutionResultKind.SingleResult, result.Kind);
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Subscribe rejected"
                }
              ]
            }
            """);
        var exception = Assert.IsType<InvalidOperationException>(listener.Exception);
        Assert.Equal("The client could not be disposed.", exception.Message);
    }

    private static async Task<IRequestExecutor> CreateExecutorAsync(
        ISourceSchemaClient client,
        SupportedOperationType supportedOperations = SupportedOperationType.Subscription,
        FusionExecutionDiagnosticEventListener? listener = null)
    {
        var services = new ServiceCollection();
        services.AddHttpClient();

        var builder = services
            .AddGraphQLGateway()
            .AddInMemoryConfiguration(
                ComposeSchemaDocument(
                    """
                    # name: events
                    type Query {
                      field: String
                    }

                    type Subscription {
                      onMessage: String
                    }
                    """));

        builder.Services.AddSingleton<ISourceSchemaClientFactory>(
            new TestSubscriptionClientFactory(client));

        if (listener is not null)
        {
            builder.AddDiagnosticEventListener(_ => listener);
        }

        FusionSetupUtilities.Configure(
            builder,
            setup => setup.ClientConfigurationModifiers.Add(
                _ => new TestSubscriptionClientConfiguration("events", supportedOperations)));

        return await services.BuildGatewayAsync(TestContext.Current.CancellationToken);
    }

    private static IOperationRequest CreateQueryRequest()
        => OperationRequestBuilder.New()
            .SetDocument(
                """
                query {
                  field
                }
                """)
            .Build();

    private static IOperationRequest CreateSubscriptionRequest()
        => OperationRequestBuilder.New()
            .SetDocument(
                """
                subscription {
                  onMessage
                }
                """)
            .Build();

    private abstract class TestSubscriptionClient : ISourceSchemaClient
    {
        public SourceSchemaClientCapabilities Capabilities => SourceSchemaClientCapabilities.None;

        public virtual IAsyncEnumerable<SourceSchemaResult> ExecuteAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public IAsyncEnumerable<SourceSchemaBatchResult> ExecuteBatchAsync(
            OperationPlanContext context,
            ImmutableArray<SourceSchemaClientRequest> requests,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public abstract IAsyncEnumerable<SourceSchemaResult> SubscribeAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            CancellationToken cancellationToken);

        public virtual ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class EmptyQueryClient : TestSubscriptionClient
    {
        public override async IAsyncEnumerable<SourceSchemaResult> ExecuteAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            yield break;
        }

        public override IAsyncEnumerable<SourceSchemaResult> SubscribeAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class YieldThenCancelQueryClient(
        MemoryArena arena,
        CancellationTokenSource cancellation,
        int resultCount) : TestSubscriptionClient
    {
        private static readonly byte[] s_payload = """{"data":{"field":"value"}}"""u8.ToArray();

        public List<SourceResultDocument> Documents { get; } = [];

        public bool EnumeratorDisposed { get; private set; }

        public override async IAsyncEnumerable<SourceSchemaResult> ExecuteAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            try
            {
                for (var i = 0; i < resultCount; i++)
                {
                    var document = SourceResultDocument.Parse(arena, s_payload, s_payload.Length);
                    Documents.Add(document);
                    yield return new SourceSchemaResult(CompactPath.Root, document);
                }

                await Task.Yield();
                cancellation.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }
            finally
            {
                EnumeratorDisposed = true;
            }
        }

        public override IAsyncEnumerable<SourceSchemaResult> SubscribeAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class ThrowingSubscriptionClient : TestSubscriptionClient
    {
        private readonly List<IMemoryArena> _mintedArenas = [];

        public IReadOnlyList<IMemoryArena> MintedArenas => _mintedArenas;

        public override async IAsyncEnumerable<SourceSchemaResult> SubscribeAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                yield break;
            }

            var arena = context.MemorySource.GetNextArena();
            _mintedArenas.Add(arena);
            arena.Rent(1);

            await Task.Yield();
            throw new InvalidOperationException("The subscription event failed after minting an arena.");
        }
    }

    private sealed class YieldThenThrowBeforeMintingSubscriptionClient : TestSubscriptionClient
    {
        private static readonly byte[] s_payload = """{"data":{"onMessage":"first"}}"""u8.ToArray();
        private readonly List<IMemoryArena> _mintedArenas = [];

        public IReadOnlyList<IMemoryArena> MintedArenas => _mintedArenas;

        public override async IAsyncEnumerable<SourceSchemaResult> SubscribeAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var arena = context.MemorySource.GetNextArena();
            _mintedArenas.Add(arena);
            var document = SourceResultDocument.Parse(arena, s_payload, s_payload.Length);

            yield return new SourceSchemaResult(CompactPath.Root, document);

            await Task.Yield();
            throw new InvalidOperationException("The next subscription event failed before minting an arena.");
        }
    }

    private sealed class RejectingSubscriptionClient : TestSubscriptionClient, ISourceSchemaClient
    {
        public override IAsyncEnumerable<SourceSchemaResult> SubscribeAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            CancellationToken cancellationToken)
            => throw new UnreachableException();

        public ValueTask<ISourceSchemaSubscription> StartSubscriptionAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            CancellationToken cancellationToken)
            => throw new GraphQLException("Subscribe rejected");

        public override ValueTask DisposeAsync()
            => throw new InvalidOperationException("The client could not be disposed.");
    }

    private sealed class RequestErrorListener : FusionExecutionDiagnosticEventListener
    {
        public Exception? Exception { get; private set; }

        public override void RequestError(RequestContext context, Exception error)
            => Exception = error;
    }

    private sealed class SingleEventSubscriptionClient(string payload) : TestSubscriptionClient
    {
        public override async IAsyncEnumerable<SourceSchemaResult> SubscribeAsync(
            OperationPlanContext context,
            SourceSchemaClientRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var bytes = Encoding.UTF8.GetBytes(payload);
            var arena = context.MemorySource.GetNextArena();
            var document = SourceResultDocument.Parse(arena, bytes, bytes.Length);

            await Task.Yield();
            yield return new SourceSchemaResult(CompactPath.Root, document);
        }
    }

    private sealed class TestSubscriptionClientFactory(ISourceSchemaClient client)
        : ISourceSchemaClientFactory
    {
        public bool CanHandle(ISourceSchemaClientConfiguration configuration)
            => configuration is TestSubscriptionClientConfiguration;

        public ISourceSchemaClient CreateClient(
            FusionSchemaDefinition schema,
            ISourceSchemaClientConfiguration configuration)
            => client;
    }

    private sealed class TestSubscriptionClientConfiguration(
        string name,
        SupportedOperationType supportedOperations)
        : ISourceSchemaClientConfiguration
    {
        public string Name { get; } = name;

        public SupportedOperationType SupportedOperations { get; } = supportedOperations;
    }
}
