using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Outbox;
using Npgsql;
using static Mocha.EntityFrameworkCore.Postgres.Tests.Helpers.SequencedOutbox;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class PostgresOutboxTransactionDispatchTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DispatchTransactionAsync_Should_SendAndDeleteOnlyItsRows_When_TwoTransactionsArePending()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        var transactionId = Guid.NewGuid();
        await InsertTransactionAsync(connectionString, provider, transactionId, 0, 3);
        await InsertTransactionAsync(connectionString, provider, Guid.NewGuid(), 1, 2);

        // act
        var result = await DispatchAsync(provider, connectionString, transactionId);

        // assert
        Assert.True(result);
        Assert.Equal(["0:0", "0:1", "0:2"], dispatch.Accepted);
        Assert.Equal(2, await MessageRows.CountOutboxAsync(connectionString, TestToken));
    }

    [Fact]
    public async Task DispatchTransactionAsync_Should_SendAllRowsInOrder_When_TransactionExceedsOneBatch()
    {
        // arrange
        const int count = PostgresMessageOutboxQueries.BatchSize + 50;
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        var transactionId = Guid.NewGuid();
        await InsertTransactionAsync(connectionString, provider, transactionId, 0, count);

        // act
        var result = await DispatchAsync(provider, connectionString, transactionId);

        // assert
        Assert.True(result);
        Assert.Equal(Enumerable.Range(0, count).Select(static index => $"0:{index}"), dispatch.Accepted);
        Assert.Equal(0, await MessageRows.CountOutboxAsync(connectionString, TestToken));
    }

    [Fact]
    public async Task DispatchTransactionAsync_Should_ReturnFalseAndKeepLaterRows_When_ASendFails()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.MessageId == "0:1"
            ? throw new InvalidOperationException("The broker is unreachable.")
            : attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        var transactionId = Guid.NewGuid();
        await InsertTransactionAsync(connectionString, provider, transactionId, 0, 3);

        // act
        var result = await DispatchAsync(provider, connectionString, transactionId);

        // assert
        Assert.False(result);
        Assert.Equal(["0:0"], dispatch.Accepted);
        Assert.Equal(
            [1, 0],
            (await MessageRows.ReadOutboxAsync(connectionString, TestToken)).Select(static row => row.TimesSent));
    }

    [Fact]
    public async Task DispatchTransactionAsync_Should_SendNothing_When_HeadRowIsLockedByAnotherSession()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        var transactionId = Guid.NewGuid();
        var ids = await InsertTransactionAsync(connectionString, provider, transactionId, 0, 3);
        await using var holder = new NpgsqlConnection(connectionString);
        await holder.OpenAsync(TestToken);
        await using var holderTransaction = await holder.BeginTransactionAsync(TestToken);
        await using (var lockCommand = holder.CreateCommand())
        {
            lockCommand.Transaction = holderTransaction;
            lockCommand.CommandText = """SELECT "id" FROM "outbox_messages" WHERE "id" = @id FOR UPDATE;""";
            lockCommand.Parameters.AddWithValue("@id", ids[0]);
            await lockCommand.ExecuteScalarAsync(TestToken);
        }

        // act
        var result = await DispatchAsync(provider, connectionString, transactionId);

        // assert
        Assert.True(result);
        Assert.Empty(dispatch.Accepted);
        Assert.Equal(
            [0, 0, 0],
            (await MessageRows.ReadOutboxAsync(connectionString, TestToken)).Select(static row => row.TimesSent));
    }

    [Fact]
    public async Task DispatchTransactionAsync_Should_SendNothing_When_HeadRowWasAlreadyAttempted()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch, static _ => { });
        var transactionId = Guid.NewGuid();

        for (var index = 0; index < 3; index++)
        {
            await MessageRows.InsertOutboxAsync(
                connectionString,
                CreateEnvelope(provider, $"0:{index}"),
                transactionId,
                1,
                TimeSpan.Zero,
                TestToken);
        }

        // act
        var result = await DispatchAsync(provider, connectionString, transactionId);

        // assert
        Assert.True(result);
        Assert.Empty(dispatch.Accepted);
        Assert.Equal(
            [1, 1, 1],
            (await MessageRows.ReadOutboxAsync(connectionString, TestToken)).Select(static row => row.TimesSent));
    }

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
}
