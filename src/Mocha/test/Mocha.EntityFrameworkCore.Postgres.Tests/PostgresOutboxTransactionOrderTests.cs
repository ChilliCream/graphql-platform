using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Middlewares;
using Mocha.Outbox;
using Mocha.Transport.InMemory;
using Npgsql;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class PostgresOutboxTransactionOrderTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan s_gateTimeout = TimeSpan.FromSeconds(5);
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ProcessAsync_Should_DispatchTransactionInWriteOrder_When_FirstMessageFailsOnce()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt is { MessageId: "0:0", Number: 1 }
            ? throw new InvalidOperationException("The broker is unreachable.")
            : attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        var ids = await InsertTransactionAsync(connectionString, provider, Guid.NewGuid(), 0, 5);
        long remaining;

        // act
        await using (StartProcessor(provider))
        {
            await MessageRows.WaitForOutboxTimesSentAsync(connectionString, ids[0], 1, s_timeout, TestToken);
            await MessageRows.MakeOutboxDueAsync(connectionString, TestToken);
            remaining = await MessageRows.WaitForOutboxCountAsync(connectionString, 0, s_timeout, TestToken);
        }

        // assert
        Assert.Equal(0, remaining);
        Assert.Equal(["0:0", "0:1", "0:2", "0:3", "0:4"], dispatch.Accepted);
    }

    [Fact]
    public async Task ProcessAsync_Should_KeepLaterMessages_When_MiddleMessageFails()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.MessageId == "0:1"
            ? throw new InvalidOperationException("The broker rejected the message.")
            : attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        var transactionId = Guid.NewGuid();
        var ids = await InsertTransactionAsync(connectionString, provider, transactionId, 0, 3);

        // act
        await using (StartProcessor(provider))
        {
            await MessageRows.WaitForOutboxTimesSentAsync(connectionString, ids[1], 1, s_timeout, TestToken);
        }

        // assert
        var rows = await MessageRows.ReadOutboxAsync(connectionString, TestToken);
        Assert.Equal(["0:0"], dispatch.Accepted);
        Assert.Equal([(ids[1], (Guid?)transactionId, 1), (ids[2], transactionId, 0)], rows);
    }

    [Fact]
    public async Task ProcessAsync_Should_DispatchOtherTransactions_When_OneTransactionFails()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.MessageId == "1:0"
            ? throw new InvalidOperationException("The broker rejected the message.")
            : attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        var failing = Guid.NewGuid();
        var ids = await InsertTransactionAsync(connectionString, provider, failing, 1, 3);
        await InsertTransactionAsync(connectionString, provider, Guid.NewGuid(), 2, 3);

        // act
        await using (StartProcessor(provider))
        {
            await MessageRows.WaitForOutboxCountAsync(connectionString, 3, s_timeout, TestToken);
            await MessageRows.WaitForOutboxTimesSentAsync(connectionString, ids[0], 1, s_timeout, TestToken);
        }

        // assert
        var rows = await MessageRows.ReadOutboxAsync(connectionString, TestToken);
        Assert.Equal(["2:0", "2:1", "2:2"], dispatch.Accepted);
        Assert.Equal([(ids[0], (Guid?)failing, 1), (ids[1], failing, 0), (ids[2], failing, 0)], rows);
    }

    [Fact]
    public async Task ProcessAsync_Should_DispatchOtherMessages_When_MessageWithoutTransactionIdFails()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.MessageId == "0:0"
            ? throw new InvalidOperationException("The broker rejected the message.")
            : attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        var ids = await InsertTransactionAsync(connectionString, provider, null, 0, 3);

        // act
        await using (StartProcessor(provider))
        {
            await MessageRows.WaitForOutboxCountAsync(connectionString, 1, s_timeout, TestToken);
            await MessageRows.WaitForOutboxTimesSentAsync(connectionString, ids[0], 1, s_timeout, TestToken);
        }

        // assert
        var rows = await MessageRows.ReadOutboxAsync(connectionString, TestToken);
        Assert.Equal(["0:1", "0:2"], dispatch.Accepted);
        Assert.Equal([(ids[0], null, 1)], rows);
    }

    [Fact]
    public async Task ProcessAsync_Should_DispatchWholeTransactionInOrder_When_LargerThanBatchSize()
    {
        // arrange
        const int count = (2 * PostgresMessageOutboxQueries.BatchSize) + 10;
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        await InsertTransactionAsync(connectionString, provider, Guid.NewGuid(), 0, count);
        long remaining;

        // act
        await using (StartProcessor(provider))
        {
            remaining = await MessageRows.WaitForOutboxCountAsync(connectionString, 0, s_timeout, TestToken);
        }

        // assert
        Assert.Equal(0, remaining);
        Assert.Equal(Enumerable.Range(0, count).Select(i => $"0:{i}"), dispatch.Accepted);
    }

    [Fact]
    public async Task ProcessAsync_Should_DispatchEachTransactionInOrder_When_TwoProcessorsShareOneTable()
    {
        // arrange
        const int transactions = 20;
        const int perTransaction = 10;
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.SendAsync());
        await using var providerA = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        await using var providerB = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        for (var transaction = 0; transaction < transactions; transaction++)
        {
            await InsertTransactionAsync(connectionString, providerA, Guid.NewGuid(), transaction, perTransaction);
        }

        long remaining;

        // act
        await using (StartProcessor(providerA))
        await using (StartProcessor(providerB))
        {
            remaining = await MessageRows.WaitForOutboxCountAsync(connectionString, 0, s_timeout, TestToken);
        }

        // assert
        var accepted = dispatch.Accepted.ToList();
        var outOfOrder = accepted
            .Select(id => id.Split(':'))
            .GroupBy(parts => parts[0], parts => int.Parse(parts[1]))
            .Where(group => !group.SequenceEqual(Enumerable.Range(0, perTransaction)))
            .Select(group => group.Key)
            .ToList();
        Assert.Equal(0, remaining);
        Assert.Equal(transactions * perTransaction, accepted.Count);
        Assert.Equal(transactions * perTransaction, accepted.Distinct().Count());
        Assert.Empty(outOfOrder);
    }

    [Fact]
    public async Task ProcessAsync_Should_SendTransactionsConcurrently_When_MaxConcurrencyIsFour()
    {
        // arrange
        const int transactions = 8;
        const int concurrency = 4;
        var connectionString = await fixture.CreateDatabaseAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = 0;
        var inFlight = 0;
        var highest = 0;
        var dispatch = new ScriptedDispatch(async attempt =>
        {
            var current = Interlocked.Increment(ref inFlight);
            InterlockedMax(ref highest, current);

            try
            {
                // The first dispatch passes. Later dispatches wait until four are in flight at once.
                if (Interlocked.Increment(ref seen) > 1)
                {
                    if (current >= concurrency)
                    {
                        release.TrySetResult();
                    }

                    if (!await WaitOrFalseAsync(release.Task))
                    {
                        release.TrySetResult();
                    }
                }

                await attempt.SendAsync();
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        });
        await using var provider = await CreateProviderAsync(
            connectionString,
            dispatch,
            static options => options.MaxConcurrency = concurrency);
        for (var transaction = 0; transaction < transactions; transaction++)
        {
            await InsertTransactionAsync(connectionString, provider, Guid.NewGuid(), transaction, 1);
        }

        long remaining;

        // act
        await using (StartProcessor(provider))
        {
            remaining = await MessageRows.WaitForOutboxCountAsync(connectionString, 0, s_timeout, TestToken);
        }

        // assert
        Assert.Equal(0, remaining);
        Assert.Equal(concurrency, Volatile.Read(ref highest));
    }

    [Fact]
    public async Task ProcessAsync_Should_SendCommittedTransaction_When_AnotherTransactionIsBeingSent()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatch = new ScriptedDispatch(async attempt =>
        {
            if (attempt.MessageId == "0:0")
            {
                held.TrySetResult();
                await WaitOrFalseAsync(release.Task);
            }

            await attempt.SendAsync();
        });
        await using var provider = await CreateProviderAsync(
            connectionString,
            dispatch,
            static options => options.MaxConcurrency = 2);
        await InsertTransactionAsync(connectionString, provider, Guid.NewGuid(), 0, 1);
        var signal = provider.GetRequiredKeyedService<IOutboxSignal>(typeof(TestDbContext));
        bool firstHeld;
        bool secondAccepted;
        bool firstStillHeld;

        // act
        await using (StartProcessor(provider))
        {
            firstHeld = await WaitOrFalseAsync(held.Task);
            await InsertTransactionAsync(connectionString, provider, Guid.NewGuid(), 1, 1);
            signal.Set();
            secondAccepted = await WaitUntilAsync(() => dispatch.Accepted.Contains("1:0"));
            firstStillHeld = !dispatch.Accepted.Contains("0:0");
            release.TrySetResult();
        }

        // assert
        Assert.True(firstHeld);
        Assert.True(secondAccepted);
        Assert.True(firstStillHeld);
    }

    [Fact]
    public async Task ProcessAsync_Should_SendOneTransactionAtATime_When_MaxConcurrencyIsOne()
    {
        // arrange
        const int transactions = 10;
        var connectionString = await fixture.CreateDatabaseAsync();
        var inFlight = 0;
        var highest = 0;
        var dispatch = new ScriptedDispatch(async attempt =>
        {
            InterlockedMax(ref highest, Interlocked.Increment(ref inFlight));

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), TestToken);
                await attempt.SendAsync();
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        });
        await using var provider = await CreateProviderAsync(
            connectionString,
            dispatch,
            static options => options.MaxConcurrency = 1);
        for (var transaction = 0; transaction < transactions; transaction++)
        {
            await InsertTransactionAsync(connectionString, provider, Guid.NewGuid(), transaction, 1);
        }

        long remaining;

        // act
        await using (StartProcessor(provider))
        {
            remaining = await MessageRows.WaitForOutboxCountAsync(connectionString, 0, s_timeout, TestToken);
        }

        // assert
        Assert.Equal(0, remaining);
        Assert.Equal(1, Volatile.Read(ref highest));
    }

    [Fact]
    public async Task ProcessAsync_Should_DispatchEachTransactionInOrder_When_MaxConcurrencyIsFour()
    {
        // arrange
        const int transactions = 20;
        const int perTransaction = 10;
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.SendAsync());
        await using var provider = await CreateProviderAsync(
            connectionString,
            dispatch,
            static options => options.MaxConcurrency = 4);
        for (var transaction = 0; transaction < transactions; transaction++)
        {
            await InsertTransactionAsync(connectionString, provider, Guid.NewGuid(), transaction, perTransaction);
        }

        long remaining;

        // act
        await using (StartProcessor(provider))
        {
            remaining = await MessageRows.WaitForOutboxCountAsync(connectionString, 0, s_timeout, TestToken);
        }

        // assert
        var accepted = dispatch.Accepted.ToList();
        var outOfOrder = accepted
            .Select(id => id.Split(':'))
            .GroupBy(parts => parts[0], parts => int.Parse(parts[1]))
            .Where(group => !group.SequenceEqual(Enumerable.Range(0, perTransaction)))
            .Select(group => group.Key)
            .ToList();
        Assert.Equal(0, remaining);
        Assert.Equal(transactions * perTransaction, accepted.Count);
        Assert.Equal(transactions * perTransaction, accepted.Distinct().Count());
        Assert.Empty(outOfOrder);
    }

    [Fact]
    public async Task ProcessAsync_Should_KeepSending_When_AdditionalSenderCannotOpenConnection()
    {
        // arrange
        // The pool holds fewer connections than the processor has senders, and a sender waits one second for one.
        const int transactions = 20;
        var connectionString = await fixture.CreateDatabaseAsync();
        var poolConnectionString = new NpgsqlConnectionStringBuilder(connectionString)
        {
            MaxPoolSize = 3,
            Timeout = 1
        }.ConnectionString;
        var dispatch = new ScriptedDispatch(async attempt =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(300), TestToken);
            await attempt.SendAsync();
        });
        await using var provider = await CreateProviderAsync(
            poolConnectionString,
            dispatch,
            static options => options.MaxConcurrency = 10);
        for (var transaction = 0; transaction < transactions; transaction++)
        {
            await InsertTransactionAsync(connectionString, provider, Guid.NewGuid(), transaction, 1);
        }

        long remaining;
        bool faulted;

        // act
        await using (var processor = StartProcessor(provider))
        {
            remaining = await MessageRows.WaitForOutboxCountAsync(connectionString, 0, s_timeout, TestToken);
            faulted = processor.Processing.IsFaulted;
        }

        // assert
        Assert.Equal(0, remaining);
        Assert.False(faulted);
    }

    [Fact]
    public async Task ProcessAsync_Should_OpenOneConnection_When_TransactionIsLargerThanBatchSize()
    {
        // arrange
        const int count = (2 * PostgresMessageOutboxQueries.BatchSize) + 10;
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        await InsertTransactionAsync(connectionString, provider, Guid.NewGuid(), 0, count);
        var connections = ConnectionCounter.Attach(provider);
        long remaining;

        // act
        await using (StartProcessor(provider))
        {
            remaining = await MessageRows.WaitForOutboxCountAsync(connectionString, 0, s_timeout, TestToken);
        }

        // assert
        Assert.Equal(0, remaining);
        Assert.Equal(1, connections.Count);
    }

    [Fact]
    public async Task ProcessAsync_Should_OpenOneConnection_When_MaxConcurrencyIsOne()
    {
        // arrange
        const int transactions = 5;
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.SendAsync());
        await using var provider = await CreateProviderAsync(
            connectionString,
            dispatch,
            static options => options.MaxConcurrency = 1);
        for (var transaction = 0; transaction < transactions; transaction++)
        {
            await InsertTransactionAsync(connectionString, provider, Guid.NewGuid(), transaction, 1);
        }

        var connections = ConnectionCounter.Attach(provider);
        long remaining;

        // act
        await using (StartProcessor(provider))
        {
            remaining = await MessageRows.WaitForOutboxCountAsync(connectionString, 0, s_timeout, TestToken);
        }

        // assert
        Assert.Equal(0, remaining);
        Assert.Equal(1, connections.Count);
    }

    [Fact]
    public async Task ProcessAsync_Should_OpenOneConnectionPerSignal_When_TransactionIsBeingSent()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatch = new ScriptedDispatch(async attempt =>
        {
            held.TrySetResult();
            await WaitOrFalseAsync(release.Task);
            await attempt.SendAsync();
        });
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        await InsertTransactionAsync(connectionString, provider, Guid.NewGuid(), 0, 1);
        var signal = provider.GetRequiredKeyedService<IOutboxSignal>(typeof(TestDbContext));
        var connections = ConnectionCounter.Attach(provider);
        bool wasHeld;
        int before;
        int after;

        // act
        await using (StartProcessor(provider))
        {
            wasHeld = await WaitOrFalseAsync(held.Task);
            before = connections.Count;
            signal.Set();
            await WaitUntilAsync(() => connections.Count > before);
            await Task.Delay(TimeSpan.FromMilliseconds(300), TestToken);
            after = connections.Count;
            release.TrySetResult();
        }

        // assert
        Assert.True(wasHeld);
        Assert.Equal(before + 1, after);
    }

    [Fact]
    public async Task ProcessAsync_Should_LookForMessagesAgain_When_AdditionalSenderWasSkipped()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatch = new ScriptedDispatch(async attempt =>
        {
            held.TrySetResult();
            await WaitOrFalseAsync(release.Task);
            await attempt.SendAsync();
        });
        await using var provider = await CreateProviderAsync(
            connectionString,
            dispatch,
            static options => options.MaxConcurrency = 2);
        await InsertTransactionAsync(connectionString, provider, Guid.NewGuid(), 0, 1);
        var signal = provider.GetRequiredKeyedService<IOutboxSignal>(typeof(TestDbContext));
        var connections = ConnectionCounter.AttachUnopenable(provider, 2);
        bool wasHeld;
        bool lookedAgain;
        long remaining;

        // act
        await using (StartProcessor(provider))
        {
            wasHeld = await WaitOrFalseAsync(held.Task);
            signal.Set();
            await WaitUntilAsync(() => connections.Count == 2);
            release.TrySetResult();
            lookedAgain = await WaitUntilAsync(() => connections.Count == 3);
            remaining = await MessageRows.CountOutboxAsync(connectionString, TestToken);
        }

        // assert
        Assert.True(wasHeld);
        Assert.True(lookedAgain);
        Assert.Equal(0, remaining);
    }

    // A wait on a gate ends after five seconds so a test on code without the feature fails by assertion.
    private static async Task<bool> WaitOrFalseAsync(Task gate)
    {
        try
        {
            await gate.WaitAsync(s_gateTimeout, TestToken);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + s_gateTimeout;

        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(10), TestToken);
        }

        return true;
    }

    private static void InterlockedMax(ref int location, int value)
    {
        int current;

        do
        {
            current = Volatile.Read(ref location);

            if (value <= current)
            {
                return;
            }
        }
        while (Interlocked.CompareExchange(ref location, value, current) != current);
    }

    /// <summary>
    /// Inserts <paramref name="count"/> due rows that share <paramref name="transactionId"/> and returns their
    /// identifiers in insert order. The message id of each row is <c>{transaction}:{index}</c>.
    /// </summary>
    private static async Task<List<Guid>> InsertTransactionAsync(
        string connectionString,
        IServiceProvider provider,
        Guid? transactionId,
        int transaction,
        int count)
    {
        var ids = new List<Guid>(count);

        for (var index = 0; index < count; index++)
        {
            ids.Add(
                await MessageRows.InsertOutboxAsync(
                    connectionString,
                    CreateEnvelope(provider, $"{transaction}:{index}"),
                    transactionId,
                    0,
                    TimeSpan.Zero,
                    TestToken));
        }

        return ids;
    }

    private static MessageEnvelope CreateEnvelope(IServiceProvider provider, string messageId)
    {
        var runtime = provider.GetRequiredService<IMessagingRuntime>();
        var type = runtime.GetMessageType(typeof(SequencedEvent));
        return new MessageEnvelope
        {
            MessageId = messageId,
            MessageType = type.Identity,
            ContentType = MessageContentType.Json.Value,
            DestinationAddress = runtime.GetPublishEndpoint(type).Address.ToString(),
            Body = JsonSerializer.SerializeToUtf8Bytes(new SequencedEvent(messageId))
        };
    }

    private static async Task<ServiceProvider> CreateProviderAsync(
        string connectionString,
        ScriptedDispatch dispatch,
        Action<PostgresOutboxOptions> configure)
    {
        var services = new ServiceCollection();
        services.AddDbContext<TestDbContext>(o => o.UseTestNpgsql(connectionString));
        var builder = services.AddMessageBus();
        builder.AddEntityFramework<TestDbContext>(ef => ef.UsePostgresOutbox(configure));
        builder.AddInMemory(t =>
        {
            t.DeclareQueue("sequenced");
            t.DispatchEndpoint("sequenced").ToQueue("sequenced").Publish<SequencedEvent>();
        });

        var provider = services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(TestToken);
        dispatch.InterceptPublishEndpoint<SequencedEvent>(runtime);
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TestDbContext>().Database.EnsureCreatedAsync(TestToken);
        return provider;
    }

    private static RunningProcessor StartProcessor(IServiceProvider provider)
    {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var processing = provider
            .GetRequiredKeyedService<PostgresOutboxProcessor>(typeof(TestDbContext))
            .ProcessAsync(cancellation.Token);
        return new RunningProcessor(processing, cancellation);
    }

    public sealed record SequencedEvent(string Name);

    /// <summary>
    /// Counts the connections the outbox processor of <see cref="TestDbContext"/> creates.
    /// </summary>
    private sealed class ConnectionCounter
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public static ConnectionCounter Attach(IServiceProvider provider) => Attach(provider, 0);

        /// <summary>
        /// Counts the connections and makes the connection with the given 1-based creation number fail to open.
        /// </summary>
        public static ConnectionCounter AttachUnopenable(IServiceProvider provider, int unopenable)
            => Attach(provider, unopenable);

        private static ConnectionCounter Attach(IServiceProvider provider, int unopenable)
        {
            var counter = new ConnectionCounter();
            var options = provider
                .GetRequiredService<IOptionsMonitor<PostgresMessageOutboxOptions>>()
                .Get(typeof(TestDbContext).FullName);
            var create = options.CreateConnection;
            options.CreateConnection = services =>
                Interlocked.Increment(ref counter._count) == unopenable
                    ? new NpgsqlConnection("Host=127.0.0.1;Port=1;Timeout=1")
                    : create(services);
            return counter;
        }
    }

    /// <summary>
    /// Stops the processor like a host does and waits until it has returned.
    /// </summary>
    private sealed class RunningProcessor(Task processing, CancellationTokenSource cancellation) : IAsyncDisposable
    {
        public Task Processing => processing;

        public async ValueTask DisposeAsync()
        {
            await cancellation.CancelAsync();
            await processing.WaitAsync(s_timeout, TestToken);
            cancellation.Dispose();
        }
    }
}
