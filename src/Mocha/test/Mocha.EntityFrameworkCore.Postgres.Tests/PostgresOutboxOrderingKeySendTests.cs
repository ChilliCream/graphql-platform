using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Outbox;
using Mocha.Transport.InMemory;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class PostgresOutboxOrderingKeySendTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    // Shorter than the polling interval of the processor, so that a poll cannot replace a missing wake-up.
    private static readonly TimeSpan s_wakeTimeout = TimeSpan.FromSeconds(5);
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PublishAsync_Should_StoreOrderingKey_When_MessagesAreWrittenAndStaged()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var provider = await CreateProviderAsync(connectionString, null);
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();

        // act
        await using (var transaction = await db.Database.BeginTransactionAsync(TestToken))
        {
            await bus.PublishAsync(new ProductChanged("written", 1), TestToken);
            await db.Outbox(bus).PublishAsync(new ProductChanged("staged:1", 1), TestToken);
            await db.Outbox(bus).PublishAsync(new ProductChanged("staged:2", 1), TestToken);
            await db.Outbox(bus).PublishAsync(
                new ProductChanged("scheduled", 1),
                new PublishOptions
                {
                    ScheduledTime = DateTimeOffset.UtcNow.AddDays(1),
                    Headers = new() { ["x-ordering-key"] = "product:scheduled" }
                },
                TestToken);
            await db.SaveChangesAsync(TestToken);
            await transaction.CommitAsync(TestToken);
        }

        // assert
        Assert.Equal(
            ["product:written", "product:staged:1", "product:staged:2", null],
            await MessageRows.ReadOutboxOrderingKeysAsync(connectionString, TestToken));
    }

    [Fact]
    public async Task Handler_Should_LeaveMessagesToProcessor_When_KeyHasOlderMessage()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new ConcurrentQueue<int>();
        await using var provider = await CreateProviderAsync(
            connectionString,
            async version =>
            {
                if (version == 2)
                {
                    held.TrySetResult();
                    await release.Task.WaitAsync(s_timeout, TestToken);
                }

                sent.Enqueue(version);
            });
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var worker = provider.GetServices<IHostedService>()
            .OfType<PostgresMessageBusOutboxWorker>()
            .Single();
        await worker.StartAsync(TestToken);

        // act
        // The handler of the first request sends version 2 itself and is held by the broker. The handler of the
        // second request commits version 3 in the meantime.
        var first = bus.RequestAsync(new ChangeProduct("a", 2), TestToken).AsTask();
        await held.Task.WaitAsync(s_timeout, TestToken);
        var second = bus.RequestAsync(new ChangeProduct("a", 3), TestToken).AsTask();
        await bus.RequestAsync(new ChangeProduct("b", 1), TestToken).AsTask().WaitAsync(s_timeout, TestToken);

        // Both held transactions keep their event and their reply in the outbox.
        await MessageRows.WaitForOutboxCountAsync(connectionString, 4, s_timeout, TestToken);
        await Task.Delay(TimeSpan.FromMilliseconds(250), TestToken);
        int[] sentWhileHeld = [.. sent];
        release.SetResult();
        await Task.WhenAll(first, second).WaitAsync(s_wakeTimeout, TestToken);
        await worker.StopAsync(TestToken);

        // assert
        Assert.Equal([1], sentWhileHeld);
        Assert.Equal([1, 2, 3], sent);
    }

    private static async Task<ServiceProvider> CreateProviderAsync(
        string connectionString,
        Func<int, ValueTask>? onSend)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<TestDbContext>(o => o.UseTestNpgsql(connectionString));
        var builder = services.AddMessageBus();
        builder.AddMessage<ProductChanged>(m => m
            .UseOutboxOrderingKey<ProductChanged>(e => $"product:{e.ProductId}"));
        builder.AddRequestHandler<ChangeProductHandler>();
        builder.AddEntityFramework<TestDbContext>(ef =>
        {
            ef.UsePostgresOutbox();
            ef.UseTransaction();
        });
        builder.AddInMemory(t =>
        {
            t.DeclareQueue("products");
            t.DispatchEndpoint("products").ToQueue("products").Publish<ProductChanged>();
        });

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(TestToken);

        if (onSend is not null)
        {
            var dispatch = new ScriptedDispatch(async attempt =>
            {
                var message = JsonSerializer.Deserialize<ProductChanged>(
                    attempt.Envelope.Body.Span,
                    JsonSerializerOptions.Web)!;
                await onSend(message.Version);
                await attempt.SendAsync();
            });
            dispatch.InterceptPublishEndpoint<ProductChanged>(runtime);
        }

        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TestDbContext>().Database.EnsureCreatedAsync(TestToken);

        return provider;
    }

    public sealed record ProductChanged(string ProductId, int Version);

    public sealed record ChangeProduct(string ProductId, int Version) : IEventRequest<ProductResult>;

    public sealed record ProductResult(int Version);

    public sealed class ChangeProductHandler(IMessageBus bus)
        : IEventRequestHandler<ChangeProduct, ProductResult>
    {
        public async ValueTask<ProductResult> HandleAsync(ChangeProduct request, CancellationToken cancellationToken)
        {
            await bus.PublishAsync(new ProductChanged(request.ProductId, request.Version), cancellationToken);

            return new ProductResult(request.Version);
        }
    }
}
