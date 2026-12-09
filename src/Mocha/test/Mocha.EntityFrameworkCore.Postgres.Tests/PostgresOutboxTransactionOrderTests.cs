using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Middlewares;
using Mocha.Outbox;
using Mocha.Transport.InMemory;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class PostgresOutboxTransactionOrderTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ProcessAsync_Should_DispatchTransactionInWriteOrder_When_FirstMessageFailsOnce()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var dispatch = new ScriptedDispatch(static attempt => attempt is { MessageId: "0:0", Number: 1 }
            ? throw new InvalidOperationException("The broker is unreachable.")
            : attempt.SendAsync());
        await using var provider = await CreateProviderAsync(connectionString, dispatch);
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
        await using var provider = await CreateProviderAsync(connectionString, dispatch);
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
        await using var provider = await CreateProviderAsync(connectionString, dispatch);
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
        await using var provider = await CreateProviderAsync(connectionString, dispatch);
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
        await using var provider = await CreateProviderAsync(connectionString, dispatch);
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
        await using var providerA = await CreateProviderAsync(connectionString, dispatch);
        await using var providerB = await CreateProviderAsync(connectionString, dispatch);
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
        ScriptedDispatch dispatch)
    {
        var services = new ServiceCollection();
        services.AddDbContext<TestDbContext>(o => o.UseTestNpgsql(connectionString));
        var builder = services.AddMessageBus();
        builder.AddEntityFramework<TestDbContext>(ef => ef.UsePostgresOutbox());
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
