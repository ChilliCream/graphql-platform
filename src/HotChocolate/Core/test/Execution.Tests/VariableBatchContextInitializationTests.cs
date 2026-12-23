using GreenDonut;
using HotChocolate.Fetching;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Execution;

public sealed class VariableBatchContextInitializationTests
{
    [Fact]
    public async Task Execute_Should_SubscribeOneSchedulerToBatchDispatcher_When_VariableBatchHasSeveralSets()
    {
        // arrange
        var subscriptions = new DispatcherSubscriptions();
        var executor = await CreateExecutorAsync(subscriptions);

        using var request = OperationRequestBuilder.New()
            .SetDocument("query($value: String!) { echo(value: $value) }")
            .SetVariableValues("""[{ "value": "a" }, { "value": "b" }, { "value": "c" }, { "value": "d" }]""")
            .Build();

        // act
        await using var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(4, result.ExpectOperationResultBatch().Results.Count);
        Assert.Equal(1, subscriptions.Count);
    }

    [Fact]
    public async Task Execute_Should_LoadAllVariableSetsInOneBatch_When_ResolverUsesDataLoader()
    {
        // arrange
        var subscriptions = new DispatcherSubscriptions();
        var executor = await CreateExecutorAsync(subscriptions);

        using var request = OperationRequestBuilder.New()
            .SetDocument("query($value: String!) { loaded(value: $value) }")
            .SetVariableValues("""[{ "value": "a" }, { "value": "b" }, { "value": "c" }]""")
            .Build();

        // act
        await using var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal([3], subscriptions.BatchSizes);
        result.ExpectOperationResultBatch().Results.MatchInlineSnapshots(
        [
            """
            {
              "variableIndex": 0,
              "data": {
                "loaded": "loaded a"
              }
            }
            """,
            """
            {
              "variableIndex": 1,
              "data": {
                "loaded": "loaded b"
              }
            }
            """,
            """
            {
              "variableIndex": 2,
              "data": {
                "loaded": "loaded c"
              }
            }
            """
        ]);
    }

    [Fact]
    public async Task Execute_Should_ApplyIncludeConditionsPerVariableSet_When_SetsDiffer()
    {
        // arrange
        var executor = await CreateExecutorAsync(new DispatcherSubscriptions());

        using var request = OperationRequestBuilder.New()
            .SetDocument(
                """
                query($value: String!, $skip: Boolean!) {
                  echo(value: $value)
                  other: echo(value: $value) @skip(if: $skip)
                }
                """)
            .SetVariableValues(
                """
                [
                  { "value": "a", "skip": true },
                  { "value": "b", "skip": false },
                  { "value": "c", "skip": true }
                ]
                """)
            .Build();

        // act
        await using var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

        // assert
        result.ExpectOperationResultBatch().Results.MatchInlineSnapshots(
        [
            """
            {
              "variableIndex": 0,
              "data": {
                "echo": "a"
              }
            }
            """,
            """
            {
              "variableIndex": 1,
              "data": {
                "echo": "b",
                "other": "b"
              }
            }
            """,
            """
            {
              "variableIndex": 2,
              "data": {
                "echo": "c"
              }
            }
            """
        ]);
    }

    [Fact]
    public async Task Execute_Should_ProvideQueryRootToEveryVariableSet_When_ResolverReadsQueryRoot()
    {
        // arrange
        var executor = await CreateExecutorAsync(new DispatcherSubscriptions());

        using var request = OperationRequestBuilder.New()
            .SetDocument("query($value: String!) { fromRoot(value: $value) }")
            .SetVariableValues("""[{ "value": "a" }, { "value": "b" }, { "value": "c" }]""")
            .Build();

        // act
        await using var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

        // assert
        result.ExpectOperationResultBatch().Results.MatchInlineSnapshots(
        [
            """
            {
              "variableIndex": 0,
              "data": {
                "fromRoot": "root a"
              }
            }
            """,
            """
            {
              "variableIndex": 1,
              "data": {
                "fromRoot": "root b"
              }
            }
            """,
            """
            {
              "variableIndex": 2,
              "data": {
                "fromRoot": "root c"
              }
            }
            """
        ]);
    }

    [Fact]
    public async Task Execute_Should_FailOnlyTheAffectedVariableSet_When_NonNullFieldFailsInLaterSet()
    {
        // arrange
        var executor = await CreateExecutorAsync(new DispatcherSubscriptions());

        using var request = OperationRequestBuilder.New()
            .SetDocument("query($value: String!) { echo(value: $value) required(value: $value) }")
            .SetVariableValues("""[{ "value": "a" }, { "value": "fail" }, { "value": "c" }]""")
            .Build();

        // act
        await using var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

        // assert
        result.ExpectOperationResultBatch().Results.MatchInlineSnapshots(
        [
            """
            {
              "variableIndex": 0,
              "data": {
                "echo": "a",
                "required": "a"
              }
            }
            """,
            """
            {
              "variableIndex": 1,
              "errors": [
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "required"
                  ]
                }
              ],
              "data": null
            }
            """,
            """
            {
              "variableIndex": 2,
              "data": {
                "echo": "c",
                "required": "c"
              }
            }
            """
        ]);
    }

    [Fact]
    public async Task Execute_Should_RunMutationFieldsOneAfterAnother_When_MutationIsVariableBatch()
    {
        // arrange
        var log = new MutationLog();
        var executor = await new ServiceCollection()
            .AddSingleton(log)
            .AddGraphQL()
            .AddQueryType(d => d.Name("Query").Field("ping").Resolve("pong"))
            .AddMutationType<BatchMutation>()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        using var request = OperationRequestBuilder.New()
            .SetDocument(
                """
                mutation($value: String!) {
                  first: record(value: $value, step: 1)
                  second: record(value: $value, step: 2)
                }
                """)
            .SetVariableValues("""[{ "value": "a" }, { "value": "b" }, { "value": "c" }]""")
            .Build();

        // act
        await using var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

        // assert
        // the order in which the variable sets run is not part of this test.
        var entriesPerSet = log.Entries.Chunk(4).OrderBy(entries => entries[0], StringComparer.Ordinal);
        Assert.Equal(
            [
                ["a1 started", "a1 completed", "a2 started", "a2 completed"],
                ["b1 started", "b1 completed", "b2 started", "b2 completed"],
                ["c1 started", "c1 completed", "c2 started", "c2 completed"]
            ],
            entriesPerSet);
        result.ExpectOperationResultBatch().Results.MatchInlineSnapshots(
        [
            """
            {
              "variableIndex": 0,
              "data": {
                "first": "a1",
                "second": "a2"
              }
            }
            """,
            """
            {
              "variableIndex": 1,
              "data": {
                "first": "b1",
                "second": "b2"
              }
            }
            """,
            """
            {
              "variableIndex": 2,
              "data": {
                "first": "c1",
                "second": "c2"
              }
            }
            """
        ]);
    }

    private static ValueTask<IRequestExecutor> CreateExecutorAsync(DispatcherSubscriptions subscriptions)
    {
        var builder = new ServiceCollection()
            .AddSingleton(subscriptions)
            .AddGraphQL()
            .AddQueryType<BatchQuery>()
            .AddDataLoader<EchoDataLoader>();

        // replaces the batch dispatcher that AddGraphQL registers.
        builder.Services.AddBatchDispatcher<CountingBatchDispatcher>();

        return builder.BuildRequestExecutorAsync();
    }

    public sealed class DispatcherSubscriptions
    {
        private readonly List<int> _batchSizes = [];
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public int[] BatchSizes
        {
            get
            {
                lock (_batchSizes)
                {
                    return [.. _batchSizes];
                }
            }
        }

        public void Subscribed() => Interlocked.Increment(ref _count);

        public void Loaded(int keys)
        {
            lock (_batchSizes)
            {
                _batchSizes.Add(keys);
            }
        }
    }

    public sealed class MutationLog
    {
        private readonly List<string> _entries = [];

        public string[] Entries
        {
            get
            {
                lock (_entries)
                {
                    return [.. _entries];
                }
            }
        }

        public void Add(string entry)
        {
            lock (_entries)
            {
                _entries.Add(entry);
            }
        }
    }

    public sealed class BatchMutation
    {
        public async Task<string> RecordAsync(string value, int step, [Service] MutationLog log)
        {
            log.Add($"{value}{step} started");
            await Task.Yield();
            log.Add($"{value}{step} completed");
            return $"{value}{step}";
        }
    }

    /// <summary>
    /// Forwards to the default batch dispatcher and counts the schedulers that subscribe to it.
    /// </summary>
    private sealed class CountingBatchDispatcher(
        IDataLoaderDiagnosticEvents diagnosticEvents,
        DispatcherSubscriptions subscriptions)
        : IBatchDispatcher
    {
        private readonly BatchDispatcher _dispatcher = new(diagnosticEvents);

        public IDisposable Subscribe(IObserver<BatchDispatchEventArgs> observer)
        {
            subscriptions.Subscribed();
            return _dispatcher.Subscribe(observer);
        }

        public void BeginDispatch(CancellationToken cancellationToken = default)
            => _dispatcher.BeginDispatch(cancellationToken);

        public void Schedule(Batch batch)
            => _dispatcher.Schedule(batch);

        public void Dispose()
            => _dispatcher.Dispose();
    }

    public sealed class EchoDataLoader(
        IBatchScheduler batchScheduler,
        DataLoaderOptions options,
        DispatcherSubscriptions subscriptions)
        : BatchDataLoader<string, string>(batchScheduler, options)
    {
        protected override Task<IReadOnlyDictionary<string, string>> LoadBatchAsync(
            IReadOnlyList<string> keys,
            CancellationToken cancellationToken)
        {
            subscriptions.Loaded(keys.Count);
            return Task.FromResult<IReadOnlyDictionary<string, string>>(
                keys.ToDictionary(key => key, key => "loaded " + key));
        }
    }

    public sealed class BatchQuery
    {
        public string GetEcho(string value) => value;

        public Task<string?> GetLoadedAsync(
            string value,
            EchoDataLoader loader,
            CancellationToken cancellationToken)
            => loader.LoadAsync(value, cancellationToken);

        public string GetFromRoot(IResolverContext context, string value)
            => context.GetQueryRoot<BatchQuery>().GetRootName() + " " + value;

        public string GetRequired(string value)
            => value == "fail" ? throw new InvalidOperationException("failed") : value;

        [GraphQLIgnore]
        public string GetRootName() => "root";
    }
}
