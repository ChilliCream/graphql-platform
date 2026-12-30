using System.Runtime.CompilerServices;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Execution;

public sealed class DeferSubscriptionTests
{
    [Fact]
    public async Task Subscribe_Should_DeliverDeferredField_When_DeferHasNoArguments()
    {
        // arrange
        var executor = await CreateExecutorAsync();

        // act
        await using var result = await executor.ExecuteAsync(
            "subscription { onBookCreated { id ... @defer { title } } }",
            TestContext.Current.CancellationToken);
        var events = await ReadEventsAsync(result);

        // assert
        Assert.Equal(ExecutionResultKind.SubscriptionResult, result.Kind);
        events.MatchInlineSnapshots(
        [
            """
            {
              "data": {
                "onBookCreated": {
                  "id": 1,
                  "title": "Title 1"
                }
              }
            }
            """,
            """
            {
              "data": {
                "onBookCreated": {
                  "id": 2,
                  "title": "Title 2"
                }
              }
            }
            """
        ]);
    }

    [Fact]
    public async Task Subscribe_Should_DeliverDeferredField_When_DeferHasLabel()
    {
        // arrange
        var executor = await CreateExecutorAsync();

        // act
        await using var result = await executor.ExecuteAsync(
            "subscription { onBookCreated { id ... @defer(label: \"title\") { title } } }",
            TestContext.Current.CancellationToken);
        var events = await ReadEventsAsync(result);

        // assert
        Assert.Equal(ExecutionResultKind.SubscriptionResult, result.Kind);
        events.MatchInlineSnapshots(
        [
            """
            {
              "data": {
                "onBookCreated": {
                  "id": 1,
                  "title": "Title 1"
                }
              }
            }
            """,
            """
            {
              "data": {
                "onBookCreated": {
                  "id": 2,
                  "title": "Title 2"
                }
              }
            }
            """
        ]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Subscribe_Should_DeliverDeferredField_When_DeferIfIsVariable(bool flag)
    {
        // arrange
        var executor = await CreateExecutorAsync();
        var request = OperationRequestBuilder
            .New()
            .SetDocument(
                """
                subscription ($flag: Boolean!) {
                  onBookCreated { id ... @defer(if: $flag) { title } }
                }
                """)
            .SetVariableValues(new Dictionary<string, object?> { ["flag"] = flag })
            .Build();

        // act
        await using var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);
        var events = await ReadEventsAsync(result);

        // assert
        Assert.Equal(ExecutionResultKind.SubscriptionResult, result.Kind);
        events.MatchInlineSnapshots(
        [
            """
            {
              "data": {
                "onBookCreated": {
                  "id": 1,
                  "title": "Title 1"
                }
              }
            }
            """,
            """
            {
              "data": {
                "onBookCreated": {
                  "id": 2,
                  "title": "Title 2"
                }
              }
            }
            """
        ]);
    }

    [Fact]
    public async Task Subscribe_Should_DeliverDeferredFields_When_DeferIsNested()
    {
        // arrange
        var executor = await CreateExecutorAsync();

        // act
        await using var result = await executor.ExecuteAsync(
            """
            subscription {
              onBookCreated {
                id
                ... @defer {
                  title
                  author {
                    ... @defer { name }
                  }
                }
              }
            }
            """,
            TestContext.Current.CancellationToken);
        var events = await ReadEventsAsync(result);

        // assert
        Assert.Equal(ExecutionResultKind.SubscriptionResult, result.Kind);
        events.MatchInlineSnapshots(
        [
            """
            {
              "data": {
                "onBookCreated": {
                  "id": 1,
                  "title": "Title 1",
                  "author": {
                    "name": "Author 1"
                  }
                }
              }
            }
            """,
            """
            {
              "data": {
                "onBookCreated": {
                  "id": 2,
                  "title": "Title 2",
                  "author": {
                    "name": "Author 2"
                  }
                }
              }
            }
            """
        ]);
    }

    [Fact]
    public async Task Subscribe_Should_DeliverDeferredField_When_DeferIsOnFragmentSpread()
    {
        // arrange
        var executor = await CreateExecutorAsync();

        // act
        await using var result = await executor.ExecuteAsync(
            """
            subscription { onBookCreated { id ...BookTitle @defer } }

            fragment BookTitle on Book { title }
            """,
            TestContext.Current.CancellationToken);
        var events = await ReadEventsAsync(result);

        // assert
        Assert.Equal(ExecutionResultKind.SubscriptionResult, result.Kind);
        events.MatchInlineSnapshots(
        [
            """
            {
              "data": {
                "onBookCreated": {
                  "id": 1,
                  "title": "Title 1"
                }
              }
            }
            """,
            """
            {
              "data": {
                "onBookCreated": {
                  "id": 2,
                  "title": "Title 2"
                }
              }
            }
            """
        ]);
    }

    [Fact]
    public async Task Execute_Should_DeferFragmentInQuery_When_SubscriptionInSameDocumentRanFirst()
    {
        // arrange
        var executor = await CreateExecutorAsync();
        const string document =
            """
            subscription OnBook { onBookCreated { id ...BookTitle @defer } }

            query GetBook { book { id ...BookTitle @defer } }

            fragment BookTitle on Book { title }
            """;
        await using var subscriptionResult = await executor.ExecuteAsync(
            OperationRequestBuilder.New().SetDocument(document).SetOperationName("OnBook").Build(),
            TestContext.Current.CancellationToken);
        var events = await ReadEventsAsync(subscriptionResult);

        // act
        await using var queryResult = await executor.ExecuteAsync(
            OperationRequestBuilder.New().SetDocument(document).SetOperationName("GetBook").Build(),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(2, events.Count);
        Assert.Equal(ExecutionResultKind.DeferredResult, queryResult.Kind);
        queryResult.MatchInlineSnapshot(
            """
            {
              "data": {
                "book": {
                  "id": 1
                }
              },
              "pending": [
                {
                  "id": "2",
                  "path": [
                    "book"
                  ]
                }
              ],
              "incremental": [
                {
                  "id": "2",
                  "data": {
                    "title": "Title 1"
                  }
                }
              ],
              "completed": [
                {
                  "id": "2"
                }
              ],
              "hasNext": false
            }

            """);
    }

    private static ValueTask<IRequestExecutor> CreateExecutorAsync()
        => new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<Query>()
            .AddSubscriptionType<Subscription>()
            .ModifyOptions(o => o.EnableDefer = true)
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

    private static async Task<List<string>> ReadEventsAsync(IExecutionResult result)
    {
        var events = new List<string>();

        await foreach (var item in result.ExpectResponseStream()
            .ReadResultsAsync()
            .WithCancellation(TestContext.Current.CancellationToken))
        {
            events.Add(item.ToJson());
        }

        return events;
    }

    public sealed class Query
    {
        public Book GetBook() => new(1);
    }

    public sealed class Subscription
    {
        [Subscribe(With = nameof(StreamBooks))]
        public Book OnBookCreated([EventMessage] Book book) => book;

        public async IAsyncEnumerable<Book> StreamBooks(
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            yield return new Book(1);
            await Task.Delay(10, cancellationToken);
            yield return new Book(2);
        }
    }

    public sealed record Book(int Id)
    {
        public string GetTitle() => "Title " + Id;

        public Author GetAuthor() => new("Author " + Id);
    }

    public sealed record Author(string Name);
}
