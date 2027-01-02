using System.Text;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Language;
using HotChocolate.Transport.Formatters;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion.Execution.Clients;

public sealed class InMemorySourceSchemaClientTests : SourceSchemaClientTestBase
{
    [Fact]
    public async Task StartSubscriptionAsync_Should_ThrowGraphQLException_When_ExecutorReturnsRequestError()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var source = await CreateSourceSchemaAsync();
        var context = fixture.CreateContext();
        var request = CreateRequest(
            fixture,
            "subscription { onRejected { id } }",
            OperationType.Subscription);

        // act
        var exception = await Assert.ThrowsAsync<GraphQLException>(
            async () => await source.Client.StartSubscriptionAsync(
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
    public async Task StartSubscriptionAsync_Should_StreamEvents_When_ExecutorReturnsResponseStream()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var source = await CreateSourceSchemaAsync();
        var context = fixture.CreateContext();
        var request = CreateRequest(
            fixture,
            "subscription { onCreated { id } }",
            OperationType.Subscription);

        // act
        await using var subscription = await source.Client.StartSubscriptionAsync(
            context,
            request,
            TestContext.Current.CancellationToken);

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
            """{"onCreated":{"id":1}}""",
            """{"onCreated":{"id":2}}"""
        ]);
    }

    [Fact]
    public async Task ReadEventsAsync_Should_StreamEvents_When_StartTokenIsCancelledAfterStart()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var source = await CreateSourceSchemaAsync();
        var context = fixture.CreateContext();
        var request = CreateRequest(
            fixture,
            "subscription { onCreated { id } }",
            OperationType.Subscription);
        using var startCts = new CancellationTokenSource();
        await using var subscription = await source.Client.StartSubscriptionAsync(
            context,
            request,
            startCts.Token);
        await startCts.CancelAsync();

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
            """{"onCreated":{"id":1}}""",
            """{"onCreated":{"id":2}}"""
        ]);
    }

    [Fact]
    public async Task StartSubscriptionAsync_Should_Throw_When_ExecutorReturnsSingleResultWithData()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var source = await CreateSourceSchemaAsync();
        var context = fixture.CreateContext();
        var request = CreateRequest(fixture, "query { foo }", OperationType.Query);

        // act
        var exception = await Record.ExceptionAsync(
            async () => await source.Client.StartSubscriptionAsync(
                context,
                request,
                TestContext.Current.CancellationToken));

        // assert
        var invalidOperation = Assert.IsType<InvalidOperationException>(exception);
        Assert.Equal(
            "A subscription requires a response stream, but the source schema returned "
            + "a single result.",
            invalidOperation.Message);
    }

    [Fact]
    public async Task DisposeAsync_Should_ReleaseStream_When_SubscriptionIsNeverRead()
    {
        // arrange
        await using var fixture = await SourceSchemaClientTestFixture.CreateAsync();
        await using var source = await CreateSourceSchemaAsync();
        var context = fixture.CreateContext();
        var request = CreateRequest(
            fixture,
            "subscription { onTracked { id } }",
            OperationType.Subscription);
        var subscription = await source.Client.StartSubscriptionAsync(
            context,
            request,
            TestContext.Current.CancellationToken);
        var releasedBeforeDispose = source.Tracked.IsReleased;

        // act
        await subscription.DisposeAsync();

        // assert
        Assert.False(releasedBeforeDispose);
        Assert.True(source.Tracked.IsReleased);
    }

    private static SourceSchemaClientRequest CreateRequest(
        SourceSchemaClientTestFixture fixture,
        string operationText,
        OperationType operationType)
    {
        var sourceText = Encoding.UTF8.GetBytes(operationText);

        return new SourceSchemaClientRequest
        {
            Node = fixture.RootNode,
            SchemaName = "books",
            OperationType = operationType,
            OperationSourceText = new OperationSourceText(
                "Op",
                operationType,
                sourceText,
                OperationSourceTextHash.Compute(sourceText)),
            OperationDocument = Utf8GraphQLOperationParser.Parse(sourceText)
        };
    }

    private static async Task<SourceSchema> CreateSourceSchemaAsync()
    {
        var tracked = new TrackedStream();
        var services = new ServiceCollection();

        services.AddSingleton(tracked);
        services.AddScoped<ScopeProbe>();
        services.AddGraphQL("books")
            .AddQueryType<BooksSchema.Query>()
            .AddSubscriptionType<BooksSchema.Subscription>();

        var serviceProvider = services.BuildServiceProvider();
        var proxy = new RequestExecutorProxy(
            serviceProvider.GetRequiredService<IRequestExecutorProvider>(),
            serviceProvider.GetRequiredService<IRequestExecutorEvents>(),
            "books");

        // The proxy resolves its executor in the background, so wait until the schema is served.
        await serviceProvider
            .GetRequiredService<IRequestExecutorProvider>()
            .GetExecutorAsync("books", TestContext.Current.CancellationToken);

        return new SourceSchema(
            serviceProvider,
            new InMemorySourceSchemaClient(proxy, JsonResultFormatter.Default),
            tracked);
    }

    private sealed class SourceSchema(
        ServiceProvider services,
        InMemorySourceSchemaClient client,
        TrackedStream tracked) : IAsyncDisposable
    {
        public InMemorySourceSchemaClient Client { get; } = client;

        public TrackedStream Tracked { get; } = tracked;

        public async ValueTask DisposeAsync()
        {
            await Client.DisposeAsync();
            await services.DisposeAsync();
        }
    }

    private sealed class TrackedStream
    {
        private int _released;

        public bool IsReleased => Volatile.Read(ref _released) == 1;

        public void Release() => Interlocked.Exchange(ref _released, 1);
    }

    // A request-scoped service is disposed when the response stream of the request is disposed.
    private sealed class ScopeProbe(TrackedStream tracked) : IDisposable
    {
        public void Dispose() => tracked.Release();
    }

    private static class BooksSchema
    {
        public record Book(int Id);

        public class Query
        {
            public string Foo => "Foo";
        }

        public class Subscription
        {
            public async IAsyncEnumerable<Book> OnCreatedStream()
            {
                yield return new Book(1);

                await Task.Yield();
                yield return new Book(2);
            }

            [Subscribe(With = nameof(OnCreatedStream))]
            public Book OnCreated([EventMessage] Book book)
                => book;

            public IAsyncEnumerable<Book> OnRejectedStream()
                => throw new GraphQLException(
                    ErrorBuilder.New()
                        .SetMessage("Subscribe rejected")
                        .SetCode("REJECTED")
                        .SetPath(Path.Root.Append("onRejected"))
                        .AddLocation(new Location(1, 16))
                        .SetExtension("retryAfter", 5)
                        .Build());

            [Subscribe(With = nameof(OnRejectedStream))]
            public Book OnRejected([EventMessage] Book book)
                => book;

            public async IAsyncEnumerable<Book> OnTrackedStream([Service] ScopeProbe probe)
            {
                _ = probe;
                yield return new Book(1);
                await Task.Yield();
            }

            [Subscribe(With = nameof(OnTrackedStream))]
            public Book OnTracked([EventMessage] Book book)
                => book;
        }
    }
}
