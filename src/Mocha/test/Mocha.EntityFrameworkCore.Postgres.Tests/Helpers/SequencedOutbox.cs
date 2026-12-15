using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;
using Mocha.Outbox;
using Mocha.Transport.InMemory;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;

/// <summary>
/// Builds a message bus with a Postgres outbox whose dispatches run through a <see cref="ScriptedDispatch"/>
/// and inserts numbered outbox rows for it.
/// </summary>
internal static class SequencedOutbox
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    /// <summary>
    /// Inserts <paramref name="count"/> due rows that share <paramref name="transactionId"/> and returns their
    /// identifiers in insert order. The message id of each row is <c>{transaction}:{index}</c>.
    /// </summary>
    public static async Task<List<Guid>> InsertTransactionAsync(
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

    public static MessageEnvelope CreateEnvelope(IServiceProvider provider, string messageId)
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

    public static async Task<ServiceProvider> CreateProviderAsync(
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

    public sealed record SequencedEvent(string Name);
}
