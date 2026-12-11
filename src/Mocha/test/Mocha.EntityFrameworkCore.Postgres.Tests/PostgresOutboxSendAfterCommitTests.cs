#if NET9_0_OR_GREATER
using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Outbox;
using Mocha.Transport.InMemory;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class PostgresOutboxSendAfterCommitTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(10);
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RequestAsync_Should_ReturnResponse_When_OutboxProcessorIsNotRunning()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var provider = await CreateProviderAsync(
            connectionString,
            new Recorder(),
            static builder => builder.AddRequestHandler<ReplyRequestHandler>(),
            static _ => { });
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var response = await bus.RequestAsync(new ReplyRequest("request"), TestToken)
            .AsTask()
            .WaitAsync(s_timeout, TestToken);
        var remaining = await MessageRows.WaitForOutboxCountAsync(connectionString, 0, s_timeout, TestToken);

        // assert
        Assert.Equal("request", response.Name);
        Assert.Equal(0, remaining);
    }

    [Fact]
    public async Task Handler_Should_SendPublishedMessages_When_OutboxProcessorIsNotRunning()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var recorder = new Recorder();
        await using var provider = await CreateProviderAsync(
            connectionString,
            recorder,
            static builder =>
            {
                builder.AddRequestHandler<PublishRequestHandler>();
                builder.AddEventHandler<PublishedEventHandler>();
            },
            static _ => { });
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.RequestAsync(new PublishRequest(), TestToken).AsTask().WaitAsync(s_timeout, TestToken);
        var received = await recorder.Received.Task.WaitAsync(s_timeout, TestToken);
        var remaining = await MessageRows.WaitForOutboxCountAsync(connectionString, 0, s_timeout, TestToken);

        // assert
        Assert.Equal("B", received);
        Assert.Equal(0, remaining);
    }

    [Fact]
    public async Task Handler_Should_SendMessagesInPublishOrder_When_ItPublishesSeveral()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var recorder = new Recorder();
        await using var provider = await CreateProviderAsync(
            connectionString,
            recorder,
            static builder =>
            {
                builder.AddRequestHandler<SequenceRequestHandler>();
                builder.AddEventHandler<SequencedEventHandler>();
            },
            static transport => transport.Endpoint("sequenced").Handler<SequencedEventHandler>().MaxConcurrency(1));
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.RequestAsync(new SequenceRequest(), TestToken).AsTask().WaitAsync(s_timeout, TestToken);
        await recorder.AllReceived.Task.WaitAsync(s_timeout, TestToken);

        // assert
        Assert.Equal([0, 1, 2, 3, 4], recorder.Sequence);
    }

    [Fact]
    public async Task Handler_Should_RunOnceAndSignalProcessor_When_SendAfterCommitFails()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var recorder = new Recorder();
        var signal = new StubOutboxSignal();
        var dispatch = new ScriptedDispatch(
            static _ => throw new InvalidOperationException("The broker is unreachable."));
        await using var provider = await CreateProviderAsync(
            connectionString,
            recorder,
            static builder =>
            {
                builder.AddRequestHandler<PublishRequestHandler>();
                builder.AddEventHandler<PublishedEventHandler>();
            },
            static _ => { },
            signal,
            dispatch);
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);

        // act
        var request = bus.RequestAsync(new PublishRequest(), cancellation.Token).AsTask();
        await WaitForSignalAsync(signal);
        await Task.Delay(TimeSpan.FromSeconds(1), TestToken);
        var handlerRuns = recorder.HandlerRuns;
        var rows = await MessageRows.ReadOutboxAsync(connectionString, TestToken);
        await cancellation.CancelAsync();

        // assert
        Assert.Equal(1, handlerRuns);
        Assert.Equal([1, 0], rows.Select(static row => row.TimesSent));
        await Task.WhenAny(request);
    }

    [Fact]
    public async Task Handler_Should_RunOnceAndSignalProcessor_When_SendAfterCommitThrows()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var recorder = new Recorder();
        var signal = new StubOutboxSignal();
        await using var provider = await CreateProviderAsync(
            connectionString,
            recorder,
            static builder =>
            {
                builder.AddRequestHandler<PublishRequestHandler>();
                builder.AddEventHandler<PublishedEventHandler>();
            },
            static _ => { },
            signal,
            dispatcher: new ThrowingTransactionDispatcher());
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);

        // act
        var request = bus.RequestAsync(new PublishRequest(), cancellation.Token).AsTask();
        await WaitForSignalAsync(signal);
        await Task.Delay(TimeSpan.FromSeconds(1), TestToken);
        var handlerRuns = recorder.HandlerRuns;
        var setCallCount = signal.SetCallCount;
        var rows = await MessageRows.ReadOutboxAsync(connectionString, TestToken);
        await cancellation.CancelAsync();

        // assert
        Assert.Equal(1, handlerRuns);
        Assert.Equal(1, setCallCount);
        Assert.Equal([0, 0], rows.Select(static row => row.TimesSent));
        await Task.WhenAny(request);
    }

    private static async Task WaitForSignalAsync(StubOutboxSignal signal)
    {
        var deadline = DateTime.UtcNow + s_timeout;

        while (signal.SetCallCount < 1 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, TestToken);
        }

        Assert.Equal(1, signal.SetCallCount);
    }

    private static async Task<ServiceProvider> CreateProviderAsync(
        string connectionString,
        Recorder recorder,
        Action<IMessageBusHostBuilder> configureBus,
        Action<IInMemoryMessagingTransportDescriptor> configureTransport,
        StubOutboxSignal? signal = null,
        ScriptedDispatch? dispatch = null,
        IOutboxTransactionDispatcher? dispatcher = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(recorder);
        services.AddDbContext<TestDbContext>(o => o.UseTestNpgsql(connectionString));
        if (signal is not null)
        {
            services.AddKeyedSingleton<IOutboxSignal>(typeof(TestDbContext), signal);
        }

        var builder = services.AddMessageBus();
        builder.AddEntityFramework<TestDbContext>(ef =>
        {
            ef.UsePostgresOutbox();
            ef.UseTransaction();
        });
        if (dispatcher is not null)
        {
            services.AddKeyedSingleton<IOutboxTransactionDispatcher>(typeof(TestDbContext), dispatcher);
        }

        configureBus(builder);
        builder.AddInMemory(configureTransport);

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(TestToken);
        dispatch?.InterceptPublishEndpoint<PublishedEvent>(runtime);

        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TestDbContext>().Database.EnsureCreatedAsync(TestToken);

        return provider;
    }

    private sealed class ThrowingTransactionDispatcher : IOutboxTransactionDispatcher
    {
        public ValueTask<bool> DispatchAsync(
            DbContext context,
            Guid transactionId,
            CancellationToken cancellationToken)
            => throw new InvalidOperationException("The outbox send threw.");
    }

    public sealed record ReplyRequest(string Name) : IEventRequest<ReplyResponse>;

    public sealed record ReplyResponse(string Name);

    public sealed record PublishRequest : IEventRequest<ReplyResponse>;

    public sealed record SequenceRequest : IEventRequest<ReplyResponse>;

    public sealed record PublishedEvent(string Name);

    public sealed record SequencedEvent(int Index);

    public sealed class ReplyRequestHandler : IEventRequestHandler<ReplyRequest, ReplyResponse>
    {
        public ValueTask<ReplyResponse> HandleAsync(ReplyRequest request, CancellationToken cancellationToken)
            => new(new ReplyResponse(request.Name));
    }

    public sealed class PublishRequestHandler(IMessageBus bus, Recorder recorder)
        : IEventRequestHandler<PublishRequest, ReplyResponse>
    {
        public async ValueTask<ReplyResponse> HandleAsync(
            PublishRequest request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref recorder.HandlerRuns);
            await bus.PublishAsync(new PublishedEvent("B"), cancellationToken);

            return new ReplyResponse("published");
        }
    }

    public sealed class SequenceRequestHandler(IMessageBus bus) : IEventRequestHandler<SequenceRequest, ReplyResponse>
    {
        public async ValueTask<ReplyResponse> HandleAsync(
            SequenceRequest request,
            CancellationToken cancellationToken)
        {
            for (var index = 0; index < 5; index++)
            {
                await bus.PublishAsync(new SequencedEvent(index), cancellationToken);
            }

            return new ReplyResponse("sequenced");
        }
    }

    public sealed class PublishedEventHandler(Recorder recorder) : IEventHandler<PublishedEvent>
    {
        public ValueTask HandleAsync(PublishedEvent message, CancellationToken cancellationToken)
        {
            recorder.Received.TrySetResult(message.Name);

            return default;
        }
    }

    public sealed class SequencedEventHandler(Recorder recorder) : IEventHandler<SequencedEvent>
    {
        public ValueTask HandleAsync(SequencedEvent message, CancellationToken cancellationToken)
        {
            recorder.Sequence.Enqueue(message.Index);
            if (recorder.Sequence.Count == 5)
            {
                recorder.AllReceived.TrySetResult();
            }

            return default;
        }
    }

    public sealed class Recorder
    {
        public int HandlerRuns;

        public ConcurrentQueue<int> Sequence { get; } = new();

        public TaskCompletionSource<string> Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource AllReceived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
#endif
