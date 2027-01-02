using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.Postgres.Middlewares;
using Mocha.Transport.Postgres.Tests.Helpers;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public sealed class BatchingTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);
    private readonly PostgresFixture _fixture;

    public BatchingTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Handler_Should_ReceiveBatch_When_SingleMessageSizeTrigger()
    {
        // arrange - MaxBatchSize=1 so each message immediately triggers a batch
        var recorder = new BatchMessageRecorder();
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await new ServiceCollection()
            .AddSingleton(recorder)
            .AddMessageBus()
            .AddBatchHandler<TestBatchHandler>(opts => opts.MaxBatchSize = 1)
            .AddPostgres(t =>
            {
                t.ConnectionString(db.ConnectionString);
                t.Endpoint("batch-ep").Handler<TestBatchHandler>().MaxConcurrency(1).MaxBatchSize(10);
            })
            .BuildTestBusAsync();

        using var scope = bus.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await messageBus.PublishAsync(new OrderCreated { OrderId = "1" }, CancellationToken.None);

        // assert
        Assert.True(await recorder.WaitAsync(s_timeout), "Batch handler was not invoked within timeout");

        var batch = Assert.IsType<IMessageBatch<OrderCreated>>(Assert.Single(recorder.Batches), exactMatch: false);
        var order = Assert.Single(batch);
        Assert.Equal(BatchCompletionMode.Size, batch.CompletionMode);
        Assert.Equal("1", order.OrderId);
    }

    [Fact]
    public async Task Handler_Should_ReceiveBatch_When_TimeoutExpires()
    {
        // arrange - high max size so only the timer triggers dispatch
        var recorder = new BatchMessageRecorder();
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await new ServiceCollection()
            .AddSingleton(recorder)
            .AddMessageBus()
            .AddBatchHandler<TestBatchHandler>(opts =>
            {
                opts.MaxBatchSize = 100;
                opts.BatchTimeout = TimeSpan.FromMilliseconds(200);
            })
            .AddPostgres(t =>
            {
                t.ConnectionString(db.ConnectionString);
                t.Endpoint("batch-ep").Handler<TestBatchHandler>().MaxConcurrency(1).MaxBatchSize(10);
            })
            .BuildTestBusAsync();

        using var scope = bus.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await messageBus.PublishAsync(new OrderCreated { OrderId = "timeout-1" }, CancellationToken.None);

        // assert - batch should arrive via timeout with 1 message
        Assert.True(await recorder.WaitAsync(s_timeout), "Batch handler was not invoked via timeout");

        var batch = Assert.IsType<IMessageBatch<OrderCreated>>(Assert.Single(recorder.Batches), exactMatch: false);
        Assert.Equal(BatchCompletionMode.Time, batch.CompletionMode);
        Assert.Equal("timeout-1", batch[0].OrderId);
    }

    [Fact]
    public async Task Handler_Should_ReceiveMultiMessageBatch_When_ConcurrentDelivery()
    {
        // arrange - MaxBatchSize=5 with MaxConcurrency=5 so all 5 pipelines call Add()
        // concurrently, filling the batch by size before any handler completes
        var recorder = new BatchMessageRecorder();
        const int messageCount = 5;
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await new ServiceCollection()
            .AddSingleton(recorder)
            .AddMessageBus()
            .AddBatchHandler<TestBatchHandler>(opts => opts.MaxBatchSize = messageCount)
            .AddPostgres(t =>
            {
                t.ConnectionString(db.ConnectionString);
                t.Endpoint("batch-ep")
                    .Handler<TestBatchHandler>()
                    .MaxConcurrency(messageCount)
                    .MaxBatchSize(messageCount);
            })
            .BuildTestBusAsync();

        using var scope = bus.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        for (var i = 0; i < messageCount; i++)
        {
            await messageBus.PublishAsync(new OrderCreated { OrderId = $"batch-{i}" }, CancellationToken.None);
        }

        // assert - all messages should arrive (possibly across multiple batches due to timing)
        Assert.True(await recorder.WaitAsync(s_timeout), "Batch handler was not invoked within timeout");

        // Allow a short window for any additional batch completions
        await recorder.WaitAsync(TimeSpan.FromSeconds(2));

        var totalMessages = recorder.Batches.Cast<IMessageBatch<OrderCreated>>().Sum(b => b.Count);
        Assert.Equal(messageCount, totalMessages);
    }

    [Fact]
    public async Task Handler_Should_ReceiveOneBatch_When_SecondMessageFollowsTheFirstIntoIt()
    {
        // arrange
        var recorder = new BatchMessageRecorder();
        var joined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var middleware = new ReceiveMiddlewareConfiguration(
            (_, next) =>
                async context =>
                {
                    // The message is in the batch once the consumer pipeline waits for it.
                    var consumed = next(context);
                    joined.TrySetResult();
                    await consumed;
                },
            "test-joined");
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var bus = await new ServiceCollection()
            .AddSingleton(recorder)
            .AddMessageBus()
            .AddBatchHandler<TestBatchHandler>(opts =>
            {
                opts.MaxBatchSize = 2;
                opts.BatchTimeout = TimeSpan.FromDays(1);
            })
            .AddPostgres(t =>
            {
                t.ConnectionString(db.ConnectionString);
                t.Endpoint("batch-ep").Handler<TestBatchHandler>().MaxConcurrency(2);
                t.UseReceive(middleware, after: PostgresReceiveMiddlewares.Parsing.Key);
            })
            .BuildTestBusAsync();

        using var scope = bus.Provider.CreateScope();
        var messageBus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await messageBus.PublishAsync(new OrderCreated { OrderId = "1" }, CancellationToken.None);
        await joined.Task.WaitAsync(s_timeout, TestContext.Current.CancellationToken);

        // act
        await messageBus.PublishAsync(new OrderCreated { OrderId = "2" }, CancellationToken.None);

        // assert
        Assert.True(await recorder.WaitAsync(s_timeout), "Batch handler was not invoked within timeout");

        var batch = Assert.IsType<IMessageBatch<OrderCreated>>(
            Assert.Single(recorder.Batches),
            exactMatch: false);
        Assert.Equal(["1", "2"], batch.Select(order => order.OrderId).Order());
    }

    public sealed class TestBatchHandler(BatchMessageRecorder recorder) : IBatchEventHandler<OrderCreated>
    {
        public ValueTask HandleAsync(IMessageBatch<OrderCreated> batch, CancellationToken cancellationToken)
        {
            recorder.Record(batch);
            return default;
        }
    }
}
