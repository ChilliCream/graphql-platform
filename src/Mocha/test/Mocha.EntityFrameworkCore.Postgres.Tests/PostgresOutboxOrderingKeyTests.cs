using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Outbox;
using Npgsql;
using static Mocha.EntityFrameworkCore.Postgres.Tests.Helpers.SequencedOutbox;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class PostgresOutboxOrderingKeyTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    // Shorter than the polling interval of the processor, so that a poll cannot replace a missing wake-up.
    private static readonly TimeSpan s_wakeTimeout = TimeSpan.FromSeconds(5);
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DispatchTransactionAsync_Should_SendNothingAndReturnFalse_When_KeyHasOlderMessage()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        var transactionId = Guid.NewGuid();
        await InsertAsync(connectionString, provider, "v2", Guid.NewGuid(), "order:1");
        await InsertAsync(connectionString, provider, "v3", transactionId, "order:1");

        // act
        var result = await DispatchAsync(provider, connectionString, transactionId);

        // assert
        Assert.False(result);
        Assert.Empty(dispatch.Accepted);
        Assert.Equal([0, 0], await ReadTimesSentAsync(connectionString));
    }

    [Fact]
    public async Task DispatchTransactionAsync_Should_StopAtWaitingMessage_When_EarlierMessagesDoNotWait()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        var transactionId = Guid.NewGuid();
        await InsertAsync(connectionString, provider, "v2", Guid.NewGuid(), "order:1");
        await InsertAsync(connectionString, provider, "unordered", transactionId, null);
        await InsertAsync(connectionString, provider, "v3", transactionId, "order:1");
        await InsertAsync(connectionString, provider, "reply", transactionId, null);

        // act
        var result = await DispatchAsync(provider, connectionString, transactionId);

        // assert
        Assert.False(result);
        Assert.Equal(["unordered"], dispatch.Accepted);
        Assert.Equal([0, 0, 0], await ReadTimesSentAsync(connectionString));
    }

    [Fact]
    public async Task DispatchTransactionAsync_Should_SendAllAndReturnFalse_When_AnotherTransactionCanWaitForKey()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        var transactionId = Guid.NewGuid();
        await InsertAsync(connectionString, provider, "v2", transactionId, "order:1");
        await InsertAsync(connectionString, provider, "v3", transactionId, "order:1");
        await InsertAsync(connectionString, provider, "v4", Guid.NewGuid(), "order:1");

        // act
        var result = await DispatchAsync(provider, connectionString, transactionId);

        // assert
        Assert.False(result);
        Assert.Equal(["v2", "v3"], dispatch.Accepted);
        Assert.Equal([0], await ReadTimesSentAsync(connectionString));
    }

    [Fact]
    public async Task ProcessAsync_Should_SendInInsertOrder_When_LaterMessageHasEarlierCreationTime()
    {
        // arrange
        // The creation time is the start of the transaction, so a transaction that started first and wrote last
        // has the earlier time.
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        await InsertAsync(connectionString, provider, "v2", Guid.NewGuid(), "order:1");
        await InsertAsync(
            connectionString,
            provider,
            "v3",
            Guid.NewGuid(),
            "order:1",
            OutboxMessageIdGenerator.Next(),
            TimeSpan.FromMinutes(-1));

        // act
        await using (StartProcessor(provider))
        {
            await MessageRows.WaitForOutboxCountAsync(connectionString, 0, s_timeout, TestToken);
        }

        // assert
        Assert.Equal(["v2", "v3"], dispatch.Accepted);
    }

    [Fact]
    public async Task ProcessAsync_Should_HoldBackOnlyItsKey_When_OlderMessageIsBeingSent()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatch = new ScriptedDispatch(async attempt =>
        {
            if (attempt.MessageId == "1:v2")
            {
                await release.Task.WaitAsync(s_timeout, TestToken);
            }

            await attempt.SendAsync();
        });
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        await InsertAsync(connectionString, provider, "1:v2", Guid.NewGuid(), "order:1");
        await InsertAsync(connectionString, provider, "1:v3", Guid.NewGuid(), "order:1");
        await InsertAsync(connectionString, provider, "2:v2", Guid.NewGuid(), "order:2");
        await InsertAsync(connectionString, provider, "2:v3", Guid.NewGuid(), "order:2");
        string[] acceptedWhileHeld;

        // act
        await using (StartProcessor(provider))
        {
            await MessageRows.WaitForOutboxCountAsync(connectionString, 2, s_timeout, TestToken);
            acceptedWhileHeld = [.. dispatch.Accepted];
            release.SetResult();
            await MessageRows.WaitForOutboxCountAsync(connectionString, 0, s_wakeTimeout, TestToken);
        }

        // assert
        Assert.Equal(["2:v2", "2:v3"], acceptedWhileHeld);
        Assert.Equal(["2:v2", "2:v3", "1:v2", "1:v3"], dispatch.Accepted);
    }

    [Fact]
    public async Task ProcessAsync_Should_HoldBackKey_When_OlderMessageFails()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt is { MessageId: "v2", Number: 1 }
            ? throw new InvalidOperationException("The broker is unreachable.")
            : attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        var failing = await InsertAsync(connectionString, provider, "v2", Guid.NewGuid(), "order:1");
        await InsertAsync(connectionString, provider, "v3", Guid.NewGuid(), "order:1");
        await InsertAsync(connectionString, provider, "other", Guid.NewGuid(), null);

        // act
        await using (StartProcessor(provider))
        {
            await MessageRows.WaitForOutboxTimesSentAsync(connectionString, failing, 1, s_timeout, TestToken);
            await MessageRows.WaitForOutboxCountAsync(connectionString, 2, s_timeout, TestToken);
        }

        var timesSent = await ReadTimesSentAsync(connectionString);
        await MessageRows.MakeOutboxDueAsync(connectionString, TestToken);

        await using (StartProcessor(provider))
        {
            await MessageRows.WaitForOutboxCountAsync(connectionString, 0, s_timeout, TestToken);
        }

        // assert
        Assert.Equal([1, 0], timesSent);
        Assert.Equal(["other", "v2", "v3"], dispatch.Accepted);
    }

    [Fact]
    public async Task ProcessAsync_Should_SendWaitingMessage_When_AnotherSessionFinishesOlderMessage()
    {
        // arrange
        // The other session stands for another application instance, which cannot signal this processor.
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        var older = await InsertAsync(connectionString, provider, "v2", Guid.NewGuid(), "order:1");
        await InsertAsync(connectionString, provider, "v3", Guid.NewGuid(), "order:1");
        await InsertAsync(connectionString, provider, "other", Guid.NewGuid(), null);
        await using var session = new NpgsqlConnection(connectionString);
        await session.OpenAsync(TestToken);
        await using var sessionTransaction = await session.BeginTransactionAsync(TestToken);
        await using var delete = session.CreateCommand();
        delete.Transaction = sessionTransaction;
        delete.CommandText = """DELETE FROM "outbox_messages" WHERE "id" = @id;""";
        delete.Parameters.AddWithValue("@id", older);
        await delete.ExecuteNonQueryAsync(TestToken);
        string[] acceptedWhileHeld;
        long remaining;

        // act
        await using (StartProcessor(provider))
        {
            await MessageRows.WaitForOutboxCountAsync(connectionString, 2, s_timeout, TestToken);
            acceptedWhileHeld = [.. dispatch.Accepted];
            await sessionTransaction.CommitAsync(TestToken);
            remaining = await MessageRows.WaitForOutboxCountAsync(connectionString, 0, s_wakeTimeout, TestToken);
        }

        // assert
        Assert.Equal(["other"], acceptedWhileHeld);
        Assert.Equal(0, remaining);
        Assert.Equal(["other", "v3"], dispatch.Accepted);
    }

    [Fact]
    public async Task ProcessAsync_Should_SendAll_When_TwoTransactionsUseKeysInOppositeOrder()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await InsertAsync(connectionString, provider, "1:a", first, "a");
        await InsertAsync(connectionString, provider, "2:b", second, "b");
        await InsertAsync(connectionString, provider, "2:a", second, "a");
        await InsertAsync(connectionString, provider, "1:b", first, "b");
        long remaining;

        // act
        await using (StartProcessor(provider))
        {
            remaining = await MessageRows.WaitForOutboxCountAsync(connectionString, 0, s_timeout, TestToken);
        }

        // assert
        var accepted = dispatch.Accepted.ToList();
        Assert.Equal(0, remaining);
        Assert.Equal(["1:a", "2:a"], accepted.Where(static id => id.EndsWith('a')));
        Assert.Equal(["2:b", "1:b"], accepted.Where(static id => id.EndsWith('b')));
    }

    [Fact]
    public async Task ProcessAsync_Should_SendAll_When_TransactionInsertsItsFirstMessageLast()
    {
        // arrange
        // A message staged with dbContext.Outbox(bus) gets its ID before a message that the bus writes, and is
        // inserted after it.
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        var mixed = Guid.NewGuid();
        var stagedId = OutboxMessageIdGenerator.Next();
        await InsertAsync(connectionString, provider, "written", mixed, "a");
        await InsertAsync(connectionString, provider, "other", Guid.NewGuid(), "a");
        await InsertAsync(connectionString, provider, "staged", mixed, "a", stagedId, TimeSpan.Zero);
        long remaining;

        // act
        await using (StartProcessor(provider))
        {
            remaining = await MessageRows.WaitForOutboxCountAsync(connectionString, 0, s_timeout, TestToken);
        }

        // assert
        Assert.Equal(0, remaining);
        Assert.Equal(["staged", "written", "other"], dispatch.Accepted);
    }

    [Fact]
    public async Task ProcessAsync_Should_SendEachKeyInInsertOrder_When_TwoProcessorsShareOneTable()
    {
        // arrange
        const int keys = 5;
        const int transactions = 40;
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.SendAsync());
        await using var providerA = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        await using var providerB = await CreateProviderAsync(connectionString, dispatch, static _ => { });

        // Every transaction writes one message for two keys.
        for (var transaction = 0; transaction < transactions; transaction++)
        {
            var transactionId = Guid.NewGuid();
            var first = transaction % keys;
            var second = (transaction + 2) % keys;
            await InsertAsync(connectionString, providerA, $"{first}:{2 * transaction}", transactionId, $"{first}");
            await InsertAsync(
                connectionString, providerA, $"{second}:{(2 * transaction) + 1}", transactionId, $"{second}");
        }

        long remaining;

        // act
        await using (StartProcessor(providerA))
        await using (StartProcessor(providerB))
        {
            remaining = await MessageRows.WaitForOutboxCountAsync(connectionString, 0, s_timeout, TestToken);
        }

        // assert
        var accepted = dispatch.Accepted.Select(static id => id.Split(':')).ToList();
        var outOfOrder = accepted
            .GroupBy(static parts => parts[0], static parts => int.Parse(parts[1]))
            .Where(static group => !group.SequenceEqual(group.Order()))
            .Select(static group => group.Key)
            .ToList();
        Assert.Equal(0, remaining);
        Assert.Equal(2 * transactions, accepted.Count);
        Assert.Empty(outOfOrder);
    }

    private static async Task<Guid> InsertAsync(
        string connectionString,
        IServiceProvider provider,
        string messageId,
        Guid transactionId,
        string? orderingKey)
    {
        var id = OutboxMessageIdGenerator.Next();
        await InsertAsync(connectionString, provider, messageId, transactionId, orderingKey, id, TimeSpan.Zero);

        return id;
    }

    private static Task InsertAsync(
        string connectionString,
        IServiceProvider provider,
        string messageId,
        Guid transactionId,
        string? orderingKey,
        Guid id,
        TimeSpan dueIn)
        => MessageRows.InsertOutboxAsync(
            connectionString,
            CreateEnvelope(provider, messageId),
            id,
            transactionId,
            orderingKey,
            dueIn,
            TestToken);

    private static async Task<List<int>> ReadTimesSentAsync(string connectionString)
        => [.. (await MessageRows.ReadOutboxAsync(connectionString, TestToken)).Select(static row => row.TimesSent)];

    private static async Task<bool> DispatchAsync(
        IServiceProvider provider,
        string connectionString,
        Guid transactionId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestToken);

        return await provider
            .GetRequiredKeyedService<PostgresOutboxProcessor>(typeof(TestDbContext))
            .DispatchTransactionAsync(connection, transactionId, TestToken);
    }

    private static RunningProcessor StartProcessor(IServiceProvider provider)
    {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var processing = provider
            .GetRequiredKeyedService<PostgresOutboxProcessor>(typeof(TestDbContext))
            .ProcessAsync(cancellation.Token);

        return new RunningProcessor(processing, cancellation);
    }

    /// <summary>
    /// Stops the processor like a host does and waits until it has returned.
    /// </summary>
    private sealed class RunningProcessor(Task processing, CancellationTokenSource cancellation) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await cancellation.CancelAsync();
            await processing.WaitAsync(s_timeout, TestToken);
            cancellation.Dispose();
        }
    }
}
