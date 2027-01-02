using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Mocha.Transport.Postgres.Tests.Helpers;
using Npgsql;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public sealed class ShutdownTests(PostgresFixture fixture)
{
    [Fact]
    public async Task StopAsync_Should_UnregisterConsumer_When_HostStops()
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync("shutdown_unregister");
        await using var provider = CreateProvider<NoOpHandler>(db.ConnectionString, new HandlerGate());
        var services = provider.GetServices<IHostedService>().ToArray();
        await StartAsync(services);
        var consumersBeforeStop = await CountConsumersAsync(db.ConnectionString);

        // act
        await StopAsync(services);

        // assert
        Assert.Equal(1, consumersBeforeStop);
        Assert.Equal(0, await CountConsumersAsync(db.ConnectionString));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopAsync_Should_ReleaseInterruptedMessages_When_HostStops(bool failAfterCancellation)
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync($"shutdown_release_{failAfterCancellation}");
        var gate = new HandlerGate { FailAfterCancellation = failAfterCancellation };
        await using var provider = CreateProvider<BlockingHandler>(db.ConnectionString, gate);
        var services = provider.GetServices<IHostedService>().ToArray();
        await StartAsync(services);
        await PublishAsync(provider, count: 2);
        await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        // act
        await StopAsync(services);

        // assert
        Assert.True(gate.Cancelled);
        Assert.Equal([(false, null, 0, false), (false, null, 0, false)], await ReadMessagesAsync(db.ConnectionString));
    }

    [Fact]
    public async Task StopAsync_Should_DeleteMessage_When_HandlerCompletesAfterStopIsRequested()
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync("shutdown_complete");
        var gate = new HandlerGate();
        await using var provider = CreateProvider<CompletingHandler>(db.ConnectionString, gate);
        var services = provider.GetServices<IHostedService>().ToArray();
        await StartAsync(services);
        await PublishAsync(provider, count: 1);
        await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        // act
        await StopAsync(services);

        // assert
        Assert.Empty(await ReadMessagesAsync(db.ConnectionString));
    }

    [Fact]
    public async Task StopAsync_Should_RecordFailure_When_DeleteFailsAfterHandlerCompletes()
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync("shutdown_delete_failure");
        var gate = new HandlerGate();
        await using var provider = CreateProvider<CompletingHandler>(db.ConnectionString, gate);
        var services = provider.GetServices<IHostedService>().ToArray();
        await StartAsync(services);
        await PublishAsync(provider, count: 1);
        await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        // the message is leased, so deleting it after the handler completes fails from here on
        await BlockMessageDeletesAsync(db.ConnectionString);

        // act
        await StopAsync(services);

        // assert
        var message = Assert.Single(await ReadMessagesAsync(db.ConnectionString));
        Assert.False(message.Leased);
        Assert.Equal(1, message.DeliveryCount);
        Assert.Contains("delete blocked", message.ErrorReason);
    }

    [Fact]
    public async Task DisposeAsync_Should_UnregisterConsumer_When_HostIsDisposedWithoutStop()
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync("dispose_unregister");
        await using var provider = CreateProvider<NoOpHandler>(db.ConnectionString, new HandlerGate());
        await StartAsync(provider.GetServices<IHostedService>().ToArray());
        var consumersBeforeDispose = await CountConsumersAsync(db.ConnectionString);

        // act
        await DisposeAsync(provider);

        // assert
        Assert.Equal(1, consumersBeforeDispose);
        Assert.Equal(0, await CountConsumersAsync(db.ConnectionString));
    }

    [Fact]
    public async Task DisposeAsync_Should_ReleaseInterruptedMessages_When_HostIsDisposedWithoutStop()
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync("dispose_release");
        // the handler takes a second to unwind after the stop cancelled it
        var gate = new HandlerGate { DelayAfterCancellation = TimeSpan.FromSeconds(1) };
        await using var provider = CreateProvider<BlockingHandler>(db.ConnectionString, gate);
        await StartAsync(provider.GetServices<IHostedService>().ToArray());
        await PublishAsync(provider, count: 2);
        await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        // act
        await DisposeAsync(provider);

        // assert
        Assert.True(gate.Cancelled);
        Assert.Equal([(false, null, 0, false), (false, null, 0, false)], await ReadMessagesAsync(db.ConnectionString));
    }

    [Fact]
    public async Task StopAsync_Should_UnregisterConsumer_When_HostIsStoppedTwiceAtOnce()
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync("shutdown_twice");
        await using var provider = CreateProvider<NoOpHandler>(db.ConnectionString, new HandlerGate());
        var services = provider.GetServices<IHostedService>().ToArray();
        await StartAsync(services);

        // act
        await Task.WhenAll(StopAsync(services), StopAsync(services));

        // assert
        Assert.Equal(0, await CountConsumersAsync(db.ConnectionString));
    }

    [Fact]
    public async Task DisposeAsync_Should_UnregisterConsumer_When_HostIsStoppedAndDisposedAtOnce()
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync("shutdown_stop_dispose");
        await using var provider = CreateProvider<NoOpHandler>(db.ConnectionString, new HandlerGate());
        var services = provider.GetServices<IHostedService>().ToArray();
        await StartAsync(services);

        // act
        await Task.WhenAll(StopAsync(services), DisposeAsync(provider));

        // assert
        Assert.Equal(0, await CountConsumersAsync(db.ConnectionString));
    }

    private static ServiceProvider CreateProvider<THandler>(
        string connectionString,
        HandlerGate gate)
        where THandler : class, IEventHandler<TestEvent>
        => new ServiceCollection()
            .AddSingleton(gate)
            .AddMessageBus()
            .AddEventHandler<THandler>()
            .AddPostgres(t =>
            {
                t.ConnectionString(connectionString);
                t.Endpoint("shutdown").Handler<THandler>().MaxConcurrency(1);
            })
            .Services.BuildServiceProvider();

    private static async Task StartAsync(IHostedService[] services)
    {
        foreach (var service in services)
        {
            await service.StartAsync(TestContext.Current.CancellationToken);
        }
    }

    private static async Task StopAsync(IHostedService[] services)
    {
        foreach (var service in Enumerable.Reverse(services))
        {
            await service.StopAsync(CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
    }

    private static Task DisposeAsync(ServiceProvider provider)
        => provider.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

    private static async Task PublishAsync(IServiceProvider provider, int count)
    {
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        for (var i = 0; i < count; i++)
        {
            await bus.PublishAsync(new TestEvent(), TestContext.Current.CancellationToken);
        }
    }

    private static async Task<long> CountConsumersAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM mocha_consumers";
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private static async Task<List<(bool Leased, string? ErrorReason, int DeliveryCount, bool Delivered)>> ReadMessagesAsync(
        string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT consumer_id IS NOT NULL, error_reason, delivery_count, last_delivered IS NOT NULL FROM mocha_message";
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var messages = new List<(bool Leased, string? ErrorReason, int DeliveryCount, bool Delivered)>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            messages.Add(
                (
                    reader.GetBoolean(0),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.GetInt32(2),
                    reader.GetBoolean(3)));
        }

        return messages;
    }

    private static async Task BlockMessageDeletesAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE FUNCTION block_message_delete() RETURNS trigger AS $$
            BEGIN
                RAISE EXCEPTION 'delete blocked';
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER block_message_delete BEFORE DELETE ON mocha_message
            FOR EACH ROW EXECUTE FUNCTION block_message_delete();
            """;
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    public sealed class TestEvent;

    public sealed class HandlerGate
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Cancelled { get; set; }
        public bool FailAfterCancellation { get; init; }
        public TimeSpan DelayAfterCancellation { get; init; }
    }

    public sealed class NoOpHandler : IEventHandler<TestEvent>
    {
        public ValueTask HandleAsync(TestEvent message, CancellationToken cancellationToken)
            => ValueTask.CompletedTask;
    }

    public sealed class BlockingHandler(HandlerGate gate) : IEventHandler<TestEvent>
    {
        public async ValueTask HandleAsync(TestEvent message, CancellationToken cancellationToken)
        {
            gate.Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                gate.Cancelled = true;
                await Task.Delay(gate.DelayAfterCancellation, CancellationToken.None);
                if (gate.FailAfterCancellation)
                {
                    throw new InvalidOperationException("Handler failed after shutdown cancellation.");
                }

                throw;
            }
        }
    }

    public sealed class CompletingHandler(HandlerGate gate) : IEventHandler<TestEvent>
    {
        public async ValueTask HandleAsync(TestEvent message, CancellationToken cancellationToken)
        {
            // completes successfully once the endpoint starts stopping
            var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var registration = cancellationToken.Register(() => stopping.TrySetResult());
            gate.Started.TrySetResult();
            await stopping.Task;
        }
    }
}
