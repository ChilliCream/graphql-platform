using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Execution;

public sealed class RequestBatchResultOrderTests
{
    private const string DeferredQuery =
        """
        {
            a: gated(gate: "initial")
            ... @defer {
                b: gated(gate: "deferred")
            }
        }
        """;

    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ExecuteAsync_Should_DeliverInitialResultBeforeDeferredPartCompletes_When_RequestIsDeferred()
    {
        // arrange
        var gates = new Gates();
        var executor = await CreateExecutorAsync(gates);
        using var request = CreateRequest(DeferredQuery);

        // act
        var execution = executor.ExecuteAsync(request, TestContext.Current.CancellationToken);
        await gates.OpenAsync("initial");
        await using var result = await execution;
        var reader = new ResultReader(result.ExpectResponseStream());
        var results = new List<string?> { await reader.ReadAsync() };
        await gates.OpenAsync("deferred");
        results.Add(await reader.ReadAsync());
        var end = await reader.ReadAsync();

        // assert
        Assert.Null(end);
        results.MatchInlineSnapshots(
        [
            """
            {
              "data": {
                "a": "initial"
              },
              "pending": [
                {
                  "id": "2",
                  "path": []
                }
              ],
              "hasNext": true
            }
            """,
            """
            {
              "incremental": [
                {
                  "id": "2",
                  "data": {
                    "b": "deferred"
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
            """
        ]);
    }

    [Fact]
    public async Task ExecuteBatchAsync_Should_DeliverInitialResultBeforeDeferredPartCompletes_When_ItemIsDeferred()
    {
        // arrange
        var gates = new Gates();
        var executor = await CreateExecutorAsync(gates);
        using var batch = new OperationRequestBatch([CreateRequest(DeferredQuery)]);
        await using var stream = await executor.ExecuteBatchAsync(batch, TestContext.Current.CancellationToken);
        var reader = new ResultReader(stream);

        // act
        // the read starts before the initial result is completed.
        var initial = reader.ReadAsync();
        await gates.OpenAsync("initial");
        var results = new List<string?> { await initial };
        await gates.OpenAsync("deferred");
        results.Add(await reader.ReadAsync());
        var end = await reader.ReadAsync();

        // assert
        Assert.Null(end);
        results.MatchInlineSnapshots(
        [
            """
            {
              "requestIndex": 0,
              "data": {
                "a": "initial"
              },
              "pending": [
                {
                  "id": "2",
                  "path": []
                }
              ],
              "hasNext": true
            }
            """,
            """
            {
              "requestIndex": 0,
              "incremental": [
                {
                  "id": "2",
                  "data": {
                    "b": "deferred"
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
            """
        ]);
    }

    [Fact]
    public async Task ExecuteBatchAsync_Should_DeliverResultsInCompletionOrder_When_DeferredAndPlainItemsAreBatched()
    {
        // arrange
        var gates = new Gates();
        var executor = await CreateExecutorAsync(gates);
        using var batch = new OperationRequestBatch(
        [
            CreateRequest(DeferredQuery),
            CreateRequest("""{ gated(gate: "plain") }""")
        ]);
        await using var stream = await executor.ExecuteBatchAsync(batch, TestContext.Current.CancellationToken);
        var reader = new ResultReader(stream);

        // act
        var first = reader.ReadAsync();
        await gates.OpenAsync("plain");
        var results = new List<string?> { await first };
        await gates.OpenAsync("initial");
        results.Add(await reader.ReadAsync());
        await gates.OpenAsync("deferred");
        results.Add(await reader.ReadAsync());
        var end = await reader.ReadAsync();

        // assert
        Assert.Null(end);
        results.MatchInlineSnapshots(
        [
            """
            {
              "requestIndex": 1,
              "data": {
                "gated": "plain"
              }
            }
            """,
            """
            {
              "requestIndex": 0,
              "data": {
                "a": "initial"
              },
              "pending": [
                {
                  "id": "2",
                  "path": []
                }
              ],
              "hasNext": true
            }
            """,
            """
            {
              "requestIndex": 0,
              "incremental": [
                {
                  "id": "2",
                  "data": {
                    "b": "deferred"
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
            """
        ]);
    }

    [Fact]
    public async Task ExecuteBatchAsync_Should_DeliverResultsInCompletionOrder_When_TwentyOperationsWait()
    {
        // arrange
        // the first item waits on its gate, the other twenty items complete while the batch is started.
        var gates = new Gates();
        var executor = await CreateExecutorAsync(gates);
        using var batch = new OperationRequestBatch(
        [
            CreateRequest("""{ gated(gate: "first") }"""),
            .. Enumerable.Range(1, 20).Select(i => CreateRequest($$"""{ echo(value: "{{i}}") }"""))
        ]);
        await using var stream = await executor.ExecuteBatchAsync(batch, TestContext.Current.CancellationToken);
        var reader = new ResultReader(stream);

        // act
        var indexes = new List<string?>();

        for (var i = 0; i < 20; i++)
        {
            indexes.Add(await reader.ReadIndexAsync());
        }

        await gates.OpenAsync("first");
        indexes.Add(await reader.ReadIndexAsync());
        var end = await reader.ReadIndexAsync();

        // assert
        Assert.Null(end);
        Assert.Equal(
            [
                "1", "2", "3", "4", "5", "6", "7", "8", "9", "10",
                "11", "12", "13", "14", "15", "16", "17", "18", "19", "20",
                "0"
            ],
            indexes);
    }

    [Fact]
    public async Task ExecuteBatchAsync_Should_DeliverResultsInCompletionOrder_When_VariableBatchHasTwentySets()
    {
        // arrange
        // the first item waits on its gate, the variable batch completes while the batch is started.
        var gates = new Gates();
        var executor = await CreateExecutorAsync(gates);
        using var batch = new OperationRequestBatch(
        [
            CreateRequest("""{ gated(gate: "first") }"""),
            OperationRequestBuilder.New()
                .SetDocument("query($value: String!) { echo(value: $value) }")
                .SetVariableValues(
                    "[" + string.Join(", ", Enumerable.Range(0, 20).Select(i => $$"""{ "value": "{{i}}" }""")) + "]")
                .Build()
        ]);
        await using var stream = await executor.ExecuteBatchAsync(batch, TestContext.Current.CancellationToken);
        var reader = new ResultReader(stream);

        // act
        var indexes = new List<string?>();

        for (var i = 0; i < 20; i++)
        {
            indexes.Add(await reader.ReadIndexAsync());
        }

        await gates.OpenAsync("first");
        indexes.Add(await reader.ReadIndexAsync());
        var end = await reader.ReadIndexAsync();

        // assert
        Assert.Null(end);
        Assert.Equal(
            [
                "1/0", "1/1", "1/2", "1/3", "1/4", "1/5", "1/6", "1/7", "1/8", "1/9",
                "1/10", "1/11", "1/12", "1/13", "1/14", "1/15", "1/16", "1/17", "1/18", "1/19",
                "0"
            ],
            indexes);
    }

    [Fact]
    public async Task ExecuteBatchAsync_Should_DeliverCompletedResultBeforeException_When_ItemFails()
    {
        // arrange
        var executor = await CreateExecutorAsync(new Gates());
        using var batch = new OperationRequestBatch(
        [
            CreateRequest("""{ echo(value: "a") }"""),
            CreateFailingRequest("second item failed", gate: null)
        ]);
        await using var stream = await executor.ExecuteBatchAsync(batch, TestContext.Current.CancellationToken);
        var reader = new ResultReader(stream);

        // act
        var result = await reader.ReadAsync();
        Task<string?> ReadNextAsync() => reader.ReadAsync();

        // assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(ReadNextAsync);
        Assert.Equal("second item failed", exception.Message);
        result.MatchInlineSnapshot(
            """
            {
              "requestIndex": 0,
              "data": {
                "echo": "a"
              }
            }
            """);
    }

    [Fact]
    public async Task ExecuteBatchAsync_Should_ThrowException_When_ItemFailsWhileReaderWaits()
    {
        // arrange
        var gates = new Gates();
        var executor = await CreateExecutorAsync(gates);
        using var batch = new OperationRequestBatch(
        [
            CreateRequest("""{ echo(value: "a") }"""),
            CreateFailingRequest("second item failed", gate: "failure")
        ]);
        await using var stream = await executor.ExecuteBatchAsync(batch, TestContext.Current.CancellationToken);
        var reader = new ResultReader(stream);

        // act
        var result = await reader.ReadAsync();
        var read = reader.ReadAsync();
        await gates.OpenAsync("failure");
        Task<string?> ReadNextAsync() => read;

        // assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(ReadNextAsync);
        Assert.Equal("second item failed", exception.Message);
        result.MatchInlineSnapshot(
            """
            {
              "requestIndex": 0,
              "data": {
                "echo": "a"
              }
            }
            """);
    }

    [Fact]
    public async Task ExecuteBatchAsync_Should_ThrowWithoutWaitingForRunningItem_When_ItemFails()
    {
        // arrange
        // the gate of the first item is never opened.
        var executor = await CreateExecutorAsync(new Gates());
        using var batch = new OperationRequestBatch(
        [
            CreateRequest("""{ gated(gate: "running") }"""),
            CreateFailingRequest("second item failed", gate: null)
        ]);
        await using var stream = await executor.ExecuteBatchAsync(batch, TestContext.Current.CancellationToken);
        var reader = new ResultReader(stream);

        // act
        Task<string?> ReadAsync() => reader.ReadAsync();

        // assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(ReadAsync);
        Assert.Equal("second item failed", exception.Message);
    }

    [Fact]
    public async Task ExecuteBatchAsync_Should_ThrowExceptionOfItemWithHighestIndex_When_SeveralItemsHaveFailed()
    {
        // arrange
        var executor = await CreateExecutorAsync(new Gates());
        using var batch = new OperationRequestBatch(
        [
            CreateFailingRequest("first item failed", gate: null),
            CreateRequest("""{ echo(value: "b") }"""),
            CreateFailingRequest("third item failed", gate: null)
        ]);
        await using var stream = await executor.ExecuteBatchAsync(batch, TestContext.Current.CancellationToken);
        var reader = new ResultReader(stream);

        // act
        var index = await reader.ReadIndexAsync();
        Task<string?> ReadNextAsync() => reader.ReadIndexAsync();

        // assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(ReadNextAsync);
        Assert.Equal("third item failed", exception.Message);
        Assert.Equal("1", index);
    }

    [Fact]
    public async Task ExecuteBatchAsync_Should_DeliverCancellationError_When_RequestIsCanceledWhileItemRuns()
    {
        // arrange
        var gates = new Gates();
        var executor = await CreateExecutorAsync(gates);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        using var batch = new OperationRequestBatch([CreateRequest("""{ gated(gate: "running") }""")]);
        await using var stream = await executor.ExecuteBatchAsync(batch, cancellation.Token);
        var reader = new ResultReader(stream);

        // act
        var read = reader.ReadAsync();
        await gates.WhenEnteredAsync("running");
        await cancellation.CancelAsync();
        var result = await read;
        var end = await reader.ReadAsync();

        // assert
        Assert.Null(end);
        result.MatchInlineSnapshot(
            """
            {
              "requestIndex": 0,
              "errors": [
                {
                  "message": "The GraphQL request execution was canceled.",
                  "extensions": {
                    "code": "HC0049"
                  }
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task ExecuteBatchAsync_Should_ThrowOperationCanceledException_When_CanceledWhileDeferredPartRuns()
    {
        // arrange
        var gates = new Gates();
        var executor = await CreateExecutorAsync(gates);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        using var batch = new OperationRequestBatch([CreateRequest(DeferredQuery)]);
        await using var stream = await executor.ExecuteBatchAsync(batch, cancellation.Token);
        var reader = new ResultReader(stream);

        // act
        var initial = reader.ReadAsync();
        await gates.OpenAsync("initial");
        var result = await initial;
        await gates.WhenEnteredAsync("deferred");
        await cancellation.CancelAsync();
        Task<string?> ReadNextAsync() => reader.ReadAsync();

        // assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(ReadNextAsync);
        result.MatchInlineSnapshot(
            """
            {
              "requestIndex": 0,
              "data": {
                "a": "initial"
              },
              "pending": [
                {
                  "id": "2",
                  "path": []
                }
              ],
              "hasNext": true
            }
            """);
    }

    private static IOperationRequest CreateRequest(string document)
        => OperationRequestBuilder.New().SetDocument(document).Build();

    // the request fails with an exception that leaves the request pipeline, after the gate if one is given.
    private static IOperationRequest CreateFailingRequest(string message, string? gate)
        => OperationRequestBuilder.New()
            .SetDocument("{ __typename }")
            .SetGlobalState("fail", message)
            .SetGlobalState("failAfter", gate)
            .Build();

    private static ValueTask<IRequestExecutor> CreateExecutorAsync(Gates gates)
        => new ServiceCollection()
            .AddSingleton(gates)
            .AddGraphQL()
            .AddQueryType<Query>()
            .ModifyOptions(o => o.EnableDefer = true)
            // a request that carries the state "fail" throws outside of the default pipeline.
            .UseRequest(
                (_, next) => async context =>
                {
                    if (!context.ContextData.TryGetValue("fail", out var message))
                    {
                        await next(context);
                        return;
                    }

                    if (context.ContextData.TryGetValue("failAfter", out var gate) && gate is string name)
                    {
                        await gates.EnterAsync(name, CancellationToken.None);
                    }

                    throw new InvalidOperationException((string?)message);
                })
            .UseDefaultPipeline()
            .BuildRequestExecutorAsync();

    /// <summary>
    /// Reads the results of a response stream one at a time.
    /// </summary>
    private sealed class ResultReader(IResponseStream stream)
    {
        private readonly IAsyncEnumerator<OperationResult> _results =
            stream.ReadResultsAsync().GetAsyncEnumerator();

        /// <summary>
        /// Reads the next result as JSON, or <c>null</c> if the stream has ended.
        /// </summary>
        public async Task<string?> ReadAsync()
        {
            if (!await _results.MoveNextAsync().AsTask().WaitAsync(s_timeout))
            {
                return null;
            }

            await using var result = _results.Current;
            return result.ToJson();
        }

        /// <summary>
        /// Reads the request index of the next result, followed by its variable index if it has one,
        /// or <c>null</c> if the stream has ended.
        /// </summary>
        public async Task<string?> ReadIndexAsync()
        {
            if (!await _results.MoveNextAsync().AsTask().WaitAsync(s_timeout))
            {
                return null;
            }

            await using var result = _results.Current;
            return result.VariableIndex is { } variableIndex
                ? $"{result.RequestIndex}/{variableIndex}"
                : $"{result.RequestIndex}";
        }
    }

    /// <summary>
    /// Named gates that resolvers wait on until the test opens them.
    /// </summary>
    public sealed class Gates
    {
        private readonly ConcurrentDictionary<string, Gate> _gates = new();

        public Task EnterAsync(string name, CancellationToken cancellationToken)
        {
            var gate = Get(name);
            gate.Entered.TrySetResult();
            return gate.Opened.Task.WaitAsync(cancellationToken);
        }

        public Task WhenEnteredAsync(string name)
            => Get(name).Entered.Task.WaitAsync(s_timeout);

        /// <summary>
        /// Opens the gate once a resolver waits on it.
        /// </summary>
        public async Task OpenAsync(string name)
        {
            await WhenEnteredAsync(name);
            Get(name).Opened.TrySetResult();
        }

        private Gate Get(string name)
            => _gates.GetOrAdd(name, static _ => new Gate());

        private sealed class Gate
        {
            public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public TaskCompletionSource Opened { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public sealed class Query
    {
        public string GetEcho(string value) => value;

        public async Task<string> GetGatedAsync(
            string gate,
            [Service] Gates gates,
            CancellationToken cancellationToken)
        {
            await gates.EnterAsync(gate, cancellationToken);
            return gate;
        }
    }
}
