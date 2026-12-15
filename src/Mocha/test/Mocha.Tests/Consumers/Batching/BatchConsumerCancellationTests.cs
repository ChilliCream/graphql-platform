using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Features;
using Mocha.Middlewares;
using Mocha.Transport.InMemory;

namespace Mocha.Tests.Consumers.Batching;

public sealed class BatchConsumerCancellationTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData("success")]
    [InlineData("receives cancelled")]
    [InlineData("processor cancelled")]
    public async Task ProcessAsync_Should_RetryLiveEntriesInOrder_When_OneReceiveInterruptsHandler(string outcome)
    {
        // arrange
        using var firstReceive = new CancellationTokenSource();
        using var otherReceives = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retried = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();
        var handler = new CallbackBatchHandler(async (batch, token) =>
        {
            token.ThrowIfCancellationRequested();
            calls.Add($"{batch.CompletionMode}:{string.Join(",", batch.Select(message => message.Id))}");
            if (batch[0].Id == "old")
            {
                started.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            else if (batch[0].Id == "live-1")
            {
                retried.SetResult();
                if (outcome != "success")
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
            }
        });
        var services = new ServiceCollection();
        services.AddMessageBus().AddInMemory().AddBatchHandler<CallbackBatchHandler>(opts => opts.MaxBatchSize = 3);
        services.AddSingleton(handler);
        services.AddSingleton<TimeProvider>(new FakeTimeProvider());
        await using var provider = services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        var consumer = runtime.Consumers.OfType<BatchConsumer<CallbackBatchHandler, TestEvent>>().Single();
        var endpoint = runtime.Router.GetInboundByConsumer(consumer).Single().Endpoint!;

        var testToken = TestContext.Current.CancellationToken;

        Task Receive(string id, CancellationToken token)
        {
            var context = new ReceiveContext
            {
                Endpoint = endpoint,
                Transport = endpoint.Transport,
                Runtime = runtime,
                CancellationToken = token
            };
            context.Features.Configure<MessageParsingFeature>(feature => feature.Message = new TestEvent { Id = id });
            return consumer.ProcessAsync(context).AsTask();
        }

        // act
        var old = Receive("old", firstReceive.Token);
        var live = new[] { Receive("live-1", otherReceives.Token), Receive("live-2", otherReceives.Token) };
        await started.Task.WaitAsync(s_timeout, testToken);
        var queued = new[] { Receive("next-1", testToken), Receive("next-2", testToken), Receive("next-3", testToken) };
        firstReceive.Cancel();

        // assert
        await Task.WhenAny(retried.Task, live[0]).WaitAsync(s_timeout, testToken);
        Assert.True(retried.Task.IsCompletedSuccessfully);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => old.WaitAsync(s_timeout, testToken));
        var expected = new List<string> { "Size:old,live-1,live-2", "Size:live-1,live-2" };
        if (outcome == "processor cancelled")
        {
            await runtime.DisposeAsync().AsTask().WaitAsync(s_timeout, testToken);
            live = [.. live, .. queued];
        }
        else
        {
            if (outcome == "receives cancelled")
            {
                otherReceives.Cancel();
            }

            await Task.WhenAll(queued).WaitAsync(s_timeout, testToken);
            expected.Add("Size:next-1,next-2,next-3");
        }

        if (outcome == "success")
        {
            await Task.WhenAll(live).WaitAsync(s_timeout, testToken);
        }
        else
        {
            await Task.WhenAll(live).WaitAsync(s_timeout, testToken)
                .ConfigureAwait(
                    ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            Assert.True(live.All(task => task.IsCanceled));
        }

        Assert.Equal(expected, calls);
    }

    [Fact]
    public async Task ProcessAsync_Should_RetryLiveEntries_When_HandlerObservesDerivedCancellationToken()
    {
        // arrange
        using var retired = new CancellationTokenSource();
        var testToken = TestContext.Current.CancellationToken;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string[]>();
        var handler = new CallbackBatchHandler(async (batch, token) =>
        {
            calls.Add(batch.Select(message => message.Id).ToArray());
            if (batch[0].Id == "old")
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, testToken);
                started.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, linked.Token);
            }
        });
        await using var provider = CreateBatchConsumerProvider(handler);
        var receive = CreateBatchReceiver(provider);

        // act
        var old = receive("old", retired.Token);
        var live = receive("live", testToken);
        await started.Task.WaitAsync(s_timeout, testToken);
        var next = Task.WhenAll(receive("next-1", testToken), receive("next-2", testToken));
        retired.Cancel();

        // assert
        await Task.WhenAll(live, next).WaitAsync(s_timeout, testToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => old.WaitAsync(s_timeout, testToken));
        Assert.Equal<string[]>([["old", "live"], ["live"], ["next-1", "next-2"]], calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessAsync_Should_PreserveSuccessfulReceives_When_BatchScopeDisposalThrows(bool cancel)
    {
        // arrange
        using var firstReceive = new CancellationTokenSource();
        var testToken = TestContext.Current.CancellationToken;
        var calls = new List<string[]>();
        var handler = new CallbackBatchHandler((batch, _) =>
        {
            calls.Add(batch.Select(message => message.Id).ToArray());
            return ValueTask.CompletedTask;
        });
        var disposals = 0;
        await using var provider = CreateBatchConsumerProvider(handler, builder =>
        {
            builder.Services.AddScoped<BatchScopeCleanup>();
            builder.UseConsume(new ConsumerMiddlewareConfiguration((_, next) => context =>
            {
                if (((IBatchConsumeContext<TestEvent>)context).Message[0].Id == "first")
                {
                    var token = context.CancellationToken;
                    context.Services.GetRequiredService<BatchScopeCleanup>().OnDispose = () =>
                    {
                        disposals++;
                        if (cancel)
                        {
                            firstReceive.Cancel();
                            token.ThrowIfCancellationRequested();
                        }

                        return ValueTask.FromException(new InvalidOperationException("Batch scope disposal failed."));
                    };
                }

                return next(context);
            }, "CaptureBatchScope"), before: "Retry");
        });
        var receive = CreateBatchReceiver(provider);

        // act
        var first = receive("first", firstReceive.Token);
        var second = receive("second", testToken);
        var next = Task.WhenAll(receive("next-1", testToken), receive("next-2", testToken));

        // assert
        await Task.WhenAll(first, second, next).WaitAsync(s_timeout, testToken);
        Assert.Equal(1, disposals);
        Assert.Equal(cancel, firstReceive.IsCancellationRequested);
        Assert.Equal<string[]>([["first", "second"], ["next-1", "next-2"]], calls);
    }

    private static ServiceProvider CreateBatchConsumerProvider(
        CallbackBatchHandler handler,
        Action<IMessageBusHostBuilder>? configure = null)
    {
        var services = new ServiceCollection();
        var builder = services.AddMessageBus().AddInMemory();
        builder.AddBatchHandler<CallbackBatchHandler>(opts => opts.MaxBatchSize = 2);
        services.AddSingleton(handler);
        services.AddSingleton<TimeProvider>(new FakeTimeProvider());
        configure?.Invoke(builder);
        return services.BuildServiceProvider();
    }

    private static Func<string, CancellationToken, Task> CreateBatchReceiver(ServiceProvider provider)
    {
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        var consumer = runtime.Consumers.OfType<BatchConsumer<CallbackBatchHandler, TestEvent>>().Single();
        var endpoint = runtime.Router.GetInboundByConsumer(consumer).Single().Endpoint!;
        return (id, token) =>
        {
            var context = new ReceiveContext
            {
                Endpoint = endpoint,
                Transport = endpoint.Transport,
                Runtime = runtime,
                CancellationToken = token
            };
            context.Features.Configure<MessageParsingFeature>(feature => feature.Message = new TestEvent { Id = id });
            return consumer.ProcessAsync(context).AsTask();
        };
    }

    private sealed class BatchScopeCleanup : IAsyncDisposable
    {
        public Func<ValueTask> OnDispose { get; set; } = null!;

        public ValueTask DisposeAsync() => OnDispose();
    }

    private sealed class CallbackBatchHandler(Func<IMessageBatch<TestEvent>, CancellationToken, ValueTask> callback)
        : IBatchEventHandler<TestEvent>
    {
        public ValueTask HandleAsync(IMessageBatch<TestEvent> batch, CancellationToken cancellationToken)
            => callback(batch, cancellationToken);
    }

    public sealed class TestEvent
    {
        public required string Id { get; init; }
    }
}
