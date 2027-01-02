using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Middlewares;
using Mocha.Testing;
using Mocha.Transport.InMemory.Tests.Helpers;

namespace Mocha.Transport.InMemory.Tests.Behaviors;

/// <summary>
/// The exception policy rules decide the redelivery of a failed batch by the exception of its
/// handler. Every test publishes two messages, which the handler gets as one batch.
/// </summary>
public sealed class BatchRedeliveryTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(PolicyScope.Bus)]
    [InlineData(PolicyScope.Transport)]
    [InlineData(PolicyScope.Endpoint)]
    public async Task BatchHandler_Should_NotBeRedelivered_When_RuleForItsExceptionOnlyRetries(
        PolicyScope scope)
    {
        // arrange
        var runs = new BatchRuns(int.MaxValue);
        var recorder = new DeliveryRecorder();
        await using var provider = await StartAsync(
            runs,
            recorder,
            scope,
            p =>
            {
                p.On<InvalidOperationException>()
                    .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant);
                p.On<Exception>().Redeliver([TimeSpan.Zero]);
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishTwoAsync(provider);
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Equal(2, runs.Count);
        Assert.Empty(recorder.Of(MessageDeliveryKind.Redelivered));
        Assert.Equal(
            [("1", typeof(BatchProcessingException)), ("2", typeof(BatchProcessingException))],
            harness
                .DeadLettered<OrderCreated>()
                .Select(d => (d.Message.OrderId, d.Exception.GetType()))
                .Order());
    }

    [Fact]
    public async Task BatchHandler_Should_RedeliverEachMessage_When_RuleForItsExceptionRedelivers()
    {
        // arrange
        var runs = new BatchRuns(int.MaxValue);
        var recorder = new DeliveryRecorder();
        await using var provider = await StartAsync(
            runs,
            recorder,
            PolicyScope.Bus,
            p =>
            {
                p.On<InvalidOperationException>().Redeliver([TimeSpan.Zero]);
                p.On<Exception>().DeadLetter();
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishTwoAsync(provider);
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        var deadLettered = harness.DeadLettered<OrderCreated>();
        Assert.Equal(2, runs.Count);
        Assert.Equal(
            deadLettered
                .Select(d => (d.Envelope.MessageId, typeof(BatchProcessingException)))
                .Order(),
            recorder
                .Of(MessageDeliveryKind.Redelivered)
                .Select(f => (f.MessageId, f.Exception!.GetType()))
                .Order());
        Assert.Equal(
            [("1", 1), ("2", 1)],
            deadLettered
                .Select(d => (d.Message.OrderId, GetDelayedRetryCount(d.Envelope)))
                .Order());
    }

    [Fact]
    public async Task BatchHandler_Should_CountRedeliveriesPerMessage_When_OneWasRedeliveredBefore()
    {
        // arrange
        var runs = new BatchRuns(1);
        var recorder = new DeliveryRecorder();
        await using var provider = await StartAsync(
            runs,
            recorder,
            PolicyScope.Bus,
            p =>
            {
                p.On<InvalidOperationException>().Redeliver([TimeSpan.Zero]);
                p.On<Exception>().DeadLetter();
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var usedUp = new PublishOptions
        {
            Headers = new() { [MessageHeaders.Retry.DelayedRetryCount.Key] = 1 }
        };

        // act
        await bus.PublishAsync(new OrderCreated { OrderId = "1" }, usedUp, TestToken);
        await bus.PublishAsync(new OrderCreated { OrderId = "2" }, TestToken);
        // The redelivered message stays alone in its batch, which is idle for the harness.
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        var deadLettered = Assert.Single(harness.DeadLettered<OrderCreated>());
        var redelivered = Assert.Single(recorder.Of(MessageDeliveryKind.Redelivered));
        Assert.Equal("1", deadLettered.Message.OrderId);
        Assert.NotEqual(deadLettered.Envelope.MessageId, redelivered.MessageId);
    }

    [Fact]
    public async Task BatchHandler_Should_DiscardEachMessage_When_RuleForItsExceptionDiscards()
    {
        // arrange
        var runs = new BatchRuns(0);
        var recorder = new DeliveryRecorder();
        // It fails the batch outside of the retry, so only the receive of each message discards.
        var failBeforeRetry = new ConsumerMiddlewareConfiguration(
            static (_, next) => context => context is IBatchConsumeContext
                ? throw new InvalidOperationException("declined")
                : next(context),
            "FailBeforeRetry");
        await using var provider = await StartAsync(
            runs,
            recorder,
            PolicyScope.Bus,
            p =>
            {
                p.On<InvalidOperationException>().Discard();
                p.On<Exception>().DeadLetter();
            },
            b => b.ConfigureMessageBus(bus => bus.UseConsume(failBeforeRetry, before: "Retry")));
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishTwoAsync(provider);
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        var discarded = recorder.Of(MessageDeliveryKind.Discarded);
        Assert.Equal(2, discarded.Select(f => f.MessageId).Distinct().Count());
        Assert.All(discarded, f => Assert.IsType<BatchProcessingException>(f.Exception));
        Assert.Empty(harness.DeadLettered<OrderCreated>());
    }

    [Fact]
    public async Task BatchHandler_Should_BeRedelivered_When_PredicateMatchesItsException()
    {
        // arrange
        var runs = new BatchRuns(1);
        var recorder = new DeliveryRecorder();
        await using var provider = await StartAsync(
            runs,
            recorder,
            PolicyScope.Bus,
            p =>
            {
                p.On<Exception>(ex => ex.Message == "declined").Redeliver([TimeSpan.Zero]);
                p.On<Exception>().DeadLetter();
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishTwoAsync(provider);
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Equal(2, runs.Count);
        Assert.Equal(2, recorder.Of(MessageDeliveryKind.Redelivered).Count);
        Assert.Equal(
            ["1", "2"],
            harness.Consumed<OrderCreated>().Select(c => c.Message.OrderId).Order());
    }

    private static int GetDelayedRetryCount(MessageEnvelope envelope)
        => envelope.Headers!.TryGetValue(
            MessageHeaders.Retry.DelayedRetryCount.Key,
            out var count)
            ? Convert.ToInt32(count)
            : 0;

    private static async Task PublishTwoAsync(IServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(new OrderCreated { OrderId = "1" }, TestToken);
        await bus.PublishAsync(new OrderCreated { OrderId = "2" }, TestToken);
    }

    private static async Task<ServiceProvider> StartAsync(
        BatchRuns runs,
        DeliveryRecorder recorder,
        PolicyScope scope,
        Action<ExceptionPolicyOptions> policy,
        Action<IMessageBusHostBuilder>? configure = null)
    {
        // The clock stands still, so a batch runs only once it holds both messages.
        var builder = new ServiceCollection()
            .AddSingleton<TimeProvider>(new FakeTimeProvider())
            .AddSingleton(runs)
            .AddMessageBusTestHarness()
            .AddMessageBus()
            .AddDiagnosticEventListener(recorder);

        builder.AddBatchHandler<OrderBatchHandler>(
            o =>
            {
                o.MaxBatchSize = 2;
                o.BatchTimeout = TimeSpan.FromHours(1);
            });

        if (scope == PolicyScope.Bus)
        {
            builder.AddResilience(policy);
        }

        configure?.Invoke(builder);
        builder.AddInMemory(
            t =>
            {
                if (scope == PolicyScope.Transport)
                {
                    t.AddResilience(policy);
                }

                var queue = t
                    .Queue("orders")
                    .Handler<OrderBatchHandler>()
                    .MaxConcurrency(2)
                    .FaultEndpoint(new Uri("memory:///q/orders_error"));

                if (scope == PolicyScope.Endpoint)
                {
                    queue.AddResilience(policy);
                }
            });

        var provider = builder.Services.BuildServiceProvider();
        // The hosted services include the worker that delivers a redelivery.
        foreach (var service in provider.GetMessagingHostedServices())
        {
            await service.StartAsync(TestToken);
        }

        return provider;
    }

    public enum PolicyScope
    {
        Bus,
        Transport,
        Endpoint
    }

    /// <summary>
    /// Counts the runs of the batch handler and fails the first <paramref name="failing"/> of them.
    /// </summary>
    public sealed class BatchRuns(int failing)
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Run()
        {
            if (Interlocked.Increment(ref _count) <= failing)
            {
                throw new InvalidOperationException("declined");
            }
        }
    }

    public sealed class OrderBatchHandler(BatchRuns runs) : IBatchEventHandler<OrderCreated>
    {
        public ValueTask HandleAsync(
            IMessageBatch<OrderCreated> batch,
            CancellationToken cancellationToken)
        {
            runs.Run();
            return default;
        }
    }
}
