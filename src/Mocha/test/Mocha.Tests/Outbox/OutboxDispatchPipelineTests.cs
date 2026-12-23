using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Mocha.Middlewares;
using Mocha.Outbox;
using Mocha.Transport.InMemory;

namespace Mocha.Tests.Outbox;

public sealed class OutboxDispatchPipelineTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);
    private static readonly DateTimeOffset s_start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Send_Should_RunDispatchMiddlewareOnce_When_MessageIsStoredAndDelivered()
    {
        // arrange
        var calls = new ConcurrentQueue<string>();
        var outbox = new CopyingOutbox();
        var recorder = new MessageRecorder();
        await using var env = await CreateBusAsync(
            outbox,
            recorder,
            new FakeTimeProvider(s_start),
            calls,
            _ => { });
        using var scope = env.Provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.SendAsync(new OutboxPing { Text = "stored" }, TestContext.Current.CancellationToken);
        var callsAtStore = calls.ToArray();
        await DeliverAsync(env.Provider, outbox.Envelopes.Single());
        var delivered = await recorder.WaitAsync(s_timeout);

        // assert
        Assert.True(delivered, "The stored message should be delivered to the handler");
        Assert.Equal(["stored"], GetTexts(recorder));
        Assert.Equal(["bus-before", "bus-after", "transport", "endpoint"], callsAtStore);
        Assert.Equal(callsAtStore, calls.ToArray());
    }

    [Fact]
    public async Task Send_Should_ReachTransport_When_DirectMessageFollowsStoredMessageOnReusedContext()
    {
        // arrange
        var calls = new ConcurrentQueue<string>();
        var contexts = new ConcurrentQueue<IDispatchContext>();
        var outbox = new CopyingOutbox();
        var recorder = new MessageRecorder();
        await using var env = await CreateBusAsync(
            outbox,
            recorder,
            new FakeTimeProvider(s_start),
            calls,
            b => b.ConfigureMessageBus(bus =>
                bus.UseDispatch(
                    new DispatchMiddlewareConfiguration(
                        (_, next) => context =>
                        {
                            contexts.Enqueue(context);

                            if (context.Message is OutboxPing { Text: "direct" })
                            {
                                context.Headers.Set(MessageHeaders.MessageKind.Key, MessageKind.Ack);
                            }

                            return next(context);
                        },
                        "RecordContext"),
                    before: "Outbox")));
        using var scope = env.Provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.SendAsync(new OutboxPing { Text = "stored" }, TestContext.Current.CancellationToken);
        await bus.SendAsync(new OutboxPing { Text = "direct" }, TestContext.Current.CancellationToken);

        // assert
        Assert.True(await recorder.WaitAsync(s_timeout), "The direct message should reach the transport");
        var recorded = contexts.ToArray();
        Assert.Same(recorded[0], recorded[1]);
        Assert.Equal(["direct"], GetTexts(recorder));
        Assert.Equal(["stored"], GetTexts(outbox));
    }

    [Fact]
    public async Task Send_Should_StoreInOutbox_When_ScheduledMessageFollowsOnReusedContext()
    {
        // arrange
        var time = new FakeTimeProvider(s_start);
        var contexts = new ConcurrentQueue<IDispatchContext>();
        var outbox = new CopyingOutbox();
        var recorder = new MessageRecorder();
        await using var env = await CreateBusAsync(
            outbox,
            recorder,
            time,
            new ConcurrentQueue<string>(),
            b => b.ConfigureMessageBus(bus =>
                bus.UseDispatch(
                    new DispatchMiddlewareConfiguration(
                        (_, next) => context =>
                        {
                            contexts.Enqueue(context);
                            return next(context);
                        },
                        "RecordContext"),
                    before: "Scheduling")));
        using var scope = env.Provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.ScheduleSendAsync(
            new OutboxPing { Text = "scheduled" },
            s_start.AddMinutes(10),
            TestContext.Current.CancellationToken);
        await bus.SendAsync(new OutboxPing { Text = "stored" }, TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromMinutes(11));
        var delivered = await recorder.WaitAsync(s_timeout);

        // assert
        Assert.True(delivered, "The scheduled message should be delivered");
        var recorded = contexts.ToArray();
        Assert.Same(recorded[0], recorded[1]);
        Assert.Equal(["scheduled"], GetTexts(recorder));
        Assert.Equal(["stored"], GetTexts(outbox));
    }

    [Fact]
    public async Task SchedulePublishAsync_Should_StoreInSchedulerAndNotInOutbox_When_OutboxIsEnabled()
    {
        // arrange
        var time = new FakeTimeProvider(s_start);
        var outbox = new CopyingOutbox();
        var recorder = new MessageRecorder();
        await using var env = await CreateBusAsync(
            outbox,
            recorder,
            time,
            new ConcurrentQueue<string>(),
            _ => { });
        using var scope = env.Provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.SchedulePublishAsync(
            new OutboxEvent { Text = "scheduled" },
            s_start.AddMinutes(10),
            TestContext.Current.CancellationToken);
        var storedInOutbox = outbox.Envelopes.Count;
        time.Advance(TimeSpan.FromMinutes(11));
        var delivered = await recorder.WaitAsync(s_timeout);

        // assert
        Assert.True(delivered, "The scheduler should deliver the message after its due time");
        Assert.Equal(0, storedInOutbox);
        Assert.Empty(outbox.Envelopes);
    }

    [Fact]
    public async Task ScheduleSendAsync_Should_RunDispatchMiddlewareOnce_When_OutboxIsEnabledAndMessageIsDelivered()
    {
        // arrange
        var time = new FakeTimeProvider(s_start);
        var calls = new ConcurrentQueue<string>();
        var outbox = new CopyingOutbox();
        var recorder = new MessageRecorder();
        await using var env = await CreateBusAsync(
            outbox,
            recorder,
            time,
            calls,
            _ => { });
        using var scope = env.Provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.ScheduleSendAsync(
            new OutboxPing { Text = "scheduled" },
            s_start.AddMinutes(10),
            TestContext.Current.CancellationToken);
        var callsAtScheduling = calls.ToArray();
        time.Advance(TimeSpan.FromMinutes(11));
        var delivered = await recorder.WaitAsync(s_timeout);

        // assert
        Assert.True(delivered, "The scheduler should deliver the message after its due time");
        Assert.Equal(["bus-before", "bus-after", "transport", "endpoint"], callsAtScheduling);
        Assert.Equal(callsAtScheduling, calls.ToArray());
    }

    private static string[] GetTexts(MessageRecorder recorder)
        => recorder.Messages.OfType<OutboxPing>().Select(m => m.Text).ToArray();

    private static string[] GetTexts(CopyingOutbox outbox)
        => outbox.Envelopes.Select(e => JsonSerializer.Deserialize<OutboxPing>(e.Body.Span)!.Text).ToArray();

    private static async Task DeliverAsync(IServiceProvider provider, MessageEnvelope envelope)
    {
        var runtime = provider.GetRequiredService<IMessagingRuntime>();
        var pools = provider.GetRequiredService<IMessagingPools>();
        var endpoint = runtime.GetDispatchEndpoint(new Uri(envelope.DestinationAddress!));
        var messageType = runtime.Messages.GetMessageType(envelope.MessageType!);
        var context = pools.DispatchContext.Get();

        try
        {
            using var scope = provider.CreateScope();
            context.Initialize(
                scope.ServiceProvider,
                endpoint,
                runtime,
                messageType,
                TestContext.Current.CancellationToken);
            context.Envelope = envelope;

            await endpoint.DispatchInternalAsync(context);
        }
        finally
        {
            pools.DispatchContext.Return(context);
        }
    }

    private static DispatchMiddlewareConfiguration CreateCallRecorder(string name, ConcurrentQueue<string> calls)
        => new(
            (_, next) => context =>
            {
                calls.Enqueue(name);
                return next(context);
            },
            name);

    private static async Task<TestEnvironment> CreateBusAsync(
        CopyingOutbox outbox,
        MessageRecorder recorder,
        FakeTimeProvider time,
        ConcurrentQueue<string> calls,
        Action<IMessageBusHostBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IMessageOutbox>(outbox);
        services.AddSingleton(recorder);
        services.AddSingleton<TimeProvider>(time);
        services.AddLogging();

        var builder = services.AddMessageBus();
        builder.ConfigureMessageBus(bus => bus.UseDispatch(CreateCallRecorder("bus-before", calls)));
        builder.UseOutboxCore();
        builder.ConfigureMessageBus(bus => bus.UseDispatch(CreateCallRecorder("bus-after", calls)));
        builder.AddRequestHandler<OutboxPingHandler>();
        builder.AddEventHandler<OutboxEventHandler>();
        configure(builder);
        builder.AddInMemory(t =>
        {
            t.UseDispatch(CreateCallRecorder("transport", calls));
            t.Endpoint("outbox-ping").Handler<OutboxPingHandler>();
            t.DispatchEndpoint("outbox-ping-dispatch")
                .ToQueue("outbox-ping")
                .Send<OutboxPing>()
                .UseDispatch(CreateCallRecorder("endpoint", calls));
        });

        var provider = services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(TestContext.Current.CancellationToken);

        var hostedServices = provider.GetServices<IHostedService>().ToList();
        foreach (var service in hostedServices)
        {
            await service.StartAsync(TestContext.Current.CancellationToken);
        }

        return new TestEnvironment(provider, hostedServices);
    }

    public sealed class OutboxPing
    {
        public required string Text { get; init; }
    }

    public sealed class OutboxEvent
    {
        public required string Text { get; init; }
    }

    public sealed class OutboxPingHandler(MessageRecorder recorder) : IEventRequestHandler<OutboxPing>
    {
        public ValueTask HandleAsync(OutboxPing message, CancellationToken cancellationToken)
        {
            recorder.Record(message);

            return default;
        }
    }

    public sealed class OutboxEventHandler(MessageRecorder recorder) : IEventHandler<OutboxEvent>
    {
        public ValueTask HandleAsync(OutboxEvent message, CancellationToken cancellationToken)
        {
            recorder.Record(message);

            return default;
        }
    }

    private sealed class CopyingOutbox : IMessageOutbox
    {
        public ConcurrentQueue<MessageEnvelope> Envelopes { get; } = [];

        public ValueTask PersistAsync(MessageEnvelope envelope, CancellationToken cancellationToken)
        {
            Envelopes.Enqueue(MessageEnvelope.CopyWithOwnedBody(envelope));

            return ValueTask.CompletedTask;
        }
    }

    private sealed class TestEnvironment(ServiceProvider provider, List<IHostedService> hostedServices)
        : IAsyncDisposable
    {
        public ServiceProvider Provider => provider;

        public async ValueTask DisposeAsync()
        {
            for (var i = hostedServices.Count - 1; i >= 0; i--)
            {
                await hostedServices[i].StopAsync(default);
            }

            await provider.DisposeAsync();
        }
    }
}
