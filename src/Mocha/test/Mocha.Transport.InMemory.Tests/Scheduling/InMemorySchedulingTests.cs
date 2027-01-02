using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Mocha.Events;
using Mocha.Middlewares;
using Mocha.Transport.InMemory.Scheduling;
using static Mocha.MessageDeliveryKind;

namespace Mocha.Transport.InMemory.Tests.Scheduling;

public sealed class InMemorySchedulingTests
{
    private static readonly TimeSpan s_deliveryTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan s_notDeliveredWindow = TimeSpan.FromMilliseconds(500);
    private static readonly DateTimeOffset s_start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ScheduledMessage_Should_NotBeDelivered_When_BeforeDueTime()
    {
        // arrange
        var recorder = new MessageRecorder();
        var time = new FakeTimeProvider(s_start);
        await using var env = await CreateBusAsync(recorder, time);

        // act
        await PublishScheduledAsync(env.Provider, s_start.AddMinutes(10));

        // assert
        Assert.False(
            await recorder.WaitAsync(s_notDeliveredWindow),
            "Message must not be delivered before its due time");
    }

    [Fact]
    public async Task ScheduledMessage_Should_BeDelivered_When_DueTimeReached()
    {
        // arrange
        var recorder = new MessageRecorder();
        var time = new FakeTimeProvider(s_start);
        await using var env = await CreateBusAsync(recorder, time);
        await PublishScheduledAsync(env.Provider, s_start.AddMinutes(10));

        // act
        time.Advance(TimeSpan.FromMinutes(11));

        // assert
        Assert.True(
            await recorder.WaitAsync(s_deliveryTimeout),
            "Message must be delivered once its due time is reached");
        var received = Assert.Single(recorder.Messages.OfType<ScheduledPing>());
        Assert.Equal("ping", received.Text);
    }

    [Fact]
    public async Task CancelScheduledMessage_Should_PreventDelivery_When_BeforeDueTime()
    {
        // arrange
        var recorder = new MessageRecorder();
        var time = new FakeTimeProvider(s_start);
        await using var env = await CreateBusAsync(recorder, time);
        var token = await ScheduleCancellableAsync(env.Provider, s_start.AddMinutes(10));

        // act
        using (var scope = env.Provider.CreateScope())
        {
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            var cancelled = await bus.CancelScheduledMessageAsync(
                token,
                TestContext.Current.CancellationToken);
            Assert.True(cancelled);
        }

        time.Advance(TimeSpan.FromMinutes(11));

        // assert
        Assert.False(
            await recorder.WaitAsync(s_notDeliveredWindow),
            "Cancelled message must never be delivered");
    }

    [Fact]
    public async Task ScheduledMessage_Should_PreserveBody_When_PooledContextReusedBeforeDue()
    {
        // arrange
        // schedule one message, then dispatch another immediately so the pooled dispatch context is
        // reused; the scheduled body must survive because the store deep-copied it.
        var recorder = new MessageRecorder();
        var time = new FakeTimeProvider(s_start);
        await using var env = await CreateBusAsync(recorder, time);

        using (var scope = env.Provider.CreateScope())
        {
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            await bus.PublishAsync(
                new ScheduledPing { Text = "scheduled" },
                new PublishOptions { ScheduledTime = s_start.AddMinutes(10) },
                TestContext.Current.CancellationToken);
            await bus.PublishAsync(
                new ScheduledPing { Text = "immediate" },
                TestContext.Current.CancellationToken);
        }

        Assert.True(
            await recorder.WaitAsync(s_deliveryTimeout),
            "The immediate message should be delivered");

        // act
        time.Advance(TimeSpan.FromMinutes(11));

        // assert
        Assert.True(
            await recorder.WaitAsync(s_deliveryTimeout),
            "The scheduled message should be delivered after its due time");
        var texts = recorder.Messages
            .OfType<ScheduledPing>()
            .Select(p => p.Text)
            .Order()
            .ToList();
        Assert.Equal(["immediate", "scheduled"], texts);
    }

    [Fact]
    public async Task ScheduledMessage_Should_RunDispatchMiddlewareOnce_When_DeliveredAfterScheduling()
    {
        // arrange
        var recorder = new MessageRecorder();
        var time = new FakeTimeProvider(s_start);
        var calls = new ConcurrentQueue<string>();
        await using var env = await CreateBusAsync(
            recorder,
            time,
            b =>
            {
                b.AddRequestHandler<ScheduledCommandHandler>();
                b.ConfigureMessageBus(bus =>
                {
                    bus.UseDispatch(CreateCallRecorder("bus-before", calls), before: "Scheduling");
                    bus.UseDispatch(CreateCallRecorder("bus-after", calls), after: "Scheduling");
                    bus.UseDispatch(CreateCallRecorder("bus-unanchored", calls));
                });
            },
            t =>
            {
                t.UseDispatch(CreateCallRecorder("transport", calls));
                t.Endpoint("scheduled-command").Handler<ScheduledCommandHandler>();
                t.DispatchEndpoint("scheduled-command-dispatch")
                    .ToQueue("scheduled-command")
                    .Send<ScheduledCommand>()
                    .UseDispatch(CreateCallRecorder("endpoint", calls));
            });
        using var scope = env.Provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.ScheduleSendAsync(
            new ScheduledCommand { Text = "command" },
            s_start.AddMinutes(10),
            TestContext.Current.CancellationToken);
        var callsAtScheduling = calls.ToArray();
        time.Advance(TimeSpan.FromMinutes(11));
        var delivered = await recorder.WaitAsync(s_deliveryTimeout);

        // assert
        Assert.True(delivered, "The scheduled message should be delivered");
        Assert.Equal(["bus-before", "bus-after", "bus-unanchored", "transport", "endpoint"], callsAtScheduling);
        Assert.Equal(callsAtScheduling, calls.ToArray());
    }

    [Fact]
    public async Task ScheduledMessage_Should_ReachTransport_When_ImmediateMessageFollowsOnReusedContext()
    {
        // arrange
        var recorder = new MessageRecorder();
        var time = new FakeTimeProvider(s_start);
        var contexts = new ConcurrentQueue<IDispatchContext>();
        await using var env = await CreateBusAsync(
            recorder,
            time,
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

        // act
        using (var scope = env.Provider.CreateScope())
        {
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            await bus.PublishAsync(
                new ScheduledPing { Text = "scheduled" },
                new PublishOptions { ScheduledTime = s_start.AddMinutes(10) },
                TestContext.Current.CancellationToken);
            await bus.PublishAsync(
                new ScheduledPing { Text = "immediate" },
                TestContext.Current.CancellationToken);
        }

        // assert
        Assert.True(await recorder.WaitAsync(s_deliveryTimeout), "The immediate message should reach the transport");
        var recorded = contexts.ToArray();
        Assert.Same(recorded[0], recorded[1]);
        var received = Assert.Single(recorder.Messages.OfType<ScheduledPing>());
        Assert.Equal("immediate", received.Text);
    }

    [Fact]
    public async Task ScheduledMessage_Should_BeDelivered_When_MessageTypeIsNotRegistered()
    {
        // arrange
        // the stored envelope names a type this host has not registered and encloses the handled type.
        var recorder = new MessageRecorder();
        var time = new FakeTimeProvider(s_start);
        await using var env = await CreateBusAsync(
            recorder,
            time,
            b => b.ConfigureMessageBus(bus =>
                bus.UseDispatch(
                    new DispatchMiddlewareConfiguration(
                        (_, next) => context =>
                        {
                            context.Envelope = new MessageEnvelope(context.Envelope!)
                            {
                                MessageType = "urn:message:Mocha.Tests:UnregisteredPing",
                                EnclosedMessageTypes = [context.MessageType!.Identity]
                            };

                            return next(context);
                        },
                        "UnregisteredMessageType"))));
        await PublishScheduledAsync(env.Provider, s_start.AddMinutes(10), "unregistered");

        // act
        time.Advance(TimeSpan.FromMinutes(11));

        // assert
        Assert.True(
            await recorder.WaitAsync(s_deliveryTimeout),
            "Message must be delivered although its message type is not registered");
        var received = Assert.Single(recorder.Messages.OfType<ScheduledPing>());
        Assert.Equal("unregistered", received.Text);
    }

    [Fact]
    public async Task ScheduledMessage_Should_BeDroppedAndWorkerContinue_When_DispatchThrows()
    {
        // arrange
        // the first message is stored with a reply destination the transport cannot resolve, so the worker
        // drops it and keeps delivering later scheduled messages.
        var recorder = new MessageRecorder();
        var time = new FakeTimeProvider(s_start);
        await using var env = await CreateBusAsync(recorder, time, AddInvalidReplyDestination);

        await PublishScheduledAsync(env.Provider, s_start.AddMinutes(5), "dropped");
        time.Advance(TimeSpan.FromMinutes(6));

        await PublishScheduledAsync(env.Provider, s_start.AddMinutes(10), "delivered");

        // act
        time.Advance(TimeSpan.FromMinutes(6));

        // assert
        Assert.True(
            await recorder.WaitAsync(s_deliveryTimeout),
            "The worker should survive a dispatch failure and deliver later messages");
        var received = Assert.Single(recorder.Messages.OfType<ScheduledPing>());
        Assert.Equal("delivered", received.Text);
    }

    [Fact]
    public async Task ScheduledMessage_Should_MarkSendSpanAsError_When_DispatchThrows()
    {
        // arrange
        var traceId = ActivityTraceId.CreateRandom().ToHexString();
        var failedSpan = new TaskCompletionSource<Activity>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Mocha",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.OperationName == "scheduler send" && activity.TraceId.ToHexString() == traceId)
                {
                    failedSpan.TrySetResult(activity);
                }
            }
        };
        ActivitySource.AddActivityListener(listener);
        var recorder = new MessageRecorder();
        var time = new FakeTimeProvider(s_start);
        await using var env = await CreateBusAsync(
            recorder,
            time,
            b =>
            {
                AddInvalidReplyDestination(b);
                AddTraceparent(b, traceId);
            });
        await PublishScheduledAsync(env.Provider, s_start.AddMinutes(5), "dropped");

        // act
        time.Advance(TimeSpan.FromMinutes(6));
        var span = await failedSpan.Task.WaitAsync(s_deliveryTimeout, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal("exception", Assert.Single(span.Events).Name);
    }

    [Fact]
    public async Task ScheduledMessage_Should_ReportDiscarded_When_DestinationCannotBeResolved()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var time = new FakeTimeProvider(s_start);
        await using var env = await CreateBusAsync(
            new MessageRecorder(),
            time,
            b =>
            {
                b.AddDiagnosticEventListener(recorder);
                AddUnresolvableDestination(b);
            });
        await PublishScheduledAsync(env.Provider, s_start.AddMinutes(5), "dropped");
        await PublishScheduledAsync(env.Provider, s_start.AddMinutes(10), "delivered");

        // act
        // the worker takes the entries in order, so the second release follows the dropped entry.
        time.Advance(TimeSpan.FromMinutes(11));
        await recorder.WaitAsync(Acknowledged, 1, TestContext.Current.CancellationToken);

        // assert
        var scheduled = recorder.Of(Scheduled)[0];
        var discarded = Assert.Single(recorder.Of(Discarded));
        Assert.Equal(
            (scheduled.MessageId, scheduled.Token),
            (discarded.MessageId, discarded.Token));
        Assert.Equal(
            (null, null, null, null),
            (discarded.Address, discarded.Broker, discarded.DeliveryId, discarded.Exception));
    }

    [Fact]
    public async Task ScheduledMessage_Should_ReportDiscardedWithError_When_ReleaseThrows()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var time = new FakeTimeProvider(s_start);
        var failure = new InvalidOperationException("The release failed.");
        var traceId = ActivityTraceId.CreateRandom().ToHexString();
        using var listener = ListenToSchedulerSend(traceId, () => throw failure);
        await using var env = await CreateBusAsync(
            new MessageRecorder(),
            time,
            b =>
            {
                b.AddDiagnosticEventListener(recorder);
                AddTraceparent(b, traceId);
            });
        await PublishScheduledAsync(env.Provider, s_start.AddMinutes(5));

        // act
        time.Advance(TimeSpan.FromMinutes(6));
        await recorder.WaitAsync(Discarded, 1, TestContext.Current.CancellationToken);

        // assert
        var discarded = Assert.Single(recorder.Of(Discarded));
        Assert.Equal(Assert.Single(recorder.Of(Scheduled)).Token, discarded.Token);
        Assert.Same(failure, discarded.Exception);
        Assert.Empty(recorder.Of(ScheduleReleased));
    }

    [Fact]
    public async Task ScheduledMessage_Should_ReportDiscarded_When_WorkerStopsBeforeRelease()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var time = new FakeTimeProvider(s_start);
        var traceId = ActivityTraceId.CreateRandom().ToHexString();
        IMessagingHostedService? worker = null;
        Task? stopped = null;
        using var listener = ListenToSchedulerSend(
            traceId,
            () =>
            {
                // cancels the worker before the call returns, the stop itself completes later.
                stopped = worker!.StopAsync(CancellationToken.None);
                throw new OperationCanceledException();
            });
        await using var env = await CreateBusAsync(
            new MessageRecorder(),
            time,
            b =>
            {
                b.AddDiagnosticEventListener(recorder);
                AddTraceparent(b, traceId);
            });
        worker = env.Provider
            .GetMessagingHostedServices()
            .OfType<InMemoryScheduledMessageWorker>()
            .Single();
        await PublishScheduledAsync(env.Provider, s_start.AddMinutes(5));

        // act
        time.Advance(TimeSpan.FromMinutes(6));
        await recorder.WaitAsync(Discarded, 1, TestContext.Current.CancellationToken);
        await stopped!;

        // assert
        var discarded = Assert.Single(recorder.Of(Discarded));
        Assert.Equal(Assert.Single(recorder.Of(Scheduled)).Token, discarded.Token);
        Assert.IsType<OperationCanceledException>(discarded.Exception);
        Assert.Empty(recorder.Of(ScheduleReleased, ScheduleRelayed));
    }

    [Fact]
    public async Task ScheduledMessage_Should_ReportRelayed_When_WorkerStopsDuringTheSend()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var time = new FakeTimeProvider(s_start);
        IMessagingHostedService? worker = null;
        Task? stopped = null;
        await using var env = await CreateBusAsync(
            new MessageRecorder(),
            time,
            b =>
            {
                b.AddDiagnosticEventListener(recorder);
                // cancels the worker before the send, the stop itself completes later.
                b.AddDiagnosticEventListener(
                    new OnTransportSending(
                        () => stopped = worker!.StopAsync(CancellationToken.None)));
            });
        worker = env.Provider
            .GetMessagingHostedServices()
            .OfType<InMemoryScheduledMessageWorker>()
            .Single();
        await PublishScheduledAsync(env.Provider, s_start.AddMinutes(5));

        // act
        time.Advance(TimeSpan.FromMinutes(6));
        await recorder.WaitAsync(ScheduleRelayed, 1, TestContext.Current.CancellationToken);
        await stopped!;

        // assert
        Assert.Equal(
            Assert.Single(recorder.Of(Scheduled)).Token,
            Assert.Single(recorder.Of(ScheduleRelayed)).Token);
        Assert.IsType<OperationCanceledException>(
            Assert.Single(recorder.Of(TransportFailed)).Exception,
            exactMatch: false);
        Assert.Empty(recorder.Of(Discarded));
    }

    [Fact]
    public async Task ScheduledMessage_Should_NotReportDiscarded_When_DispatchFailsAfterRelease()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var time = new FakeTimeProvider(s_start);
        await using var env = await CreateBusAsync(
            new MessageRecorder(),
            time,
            b =>
            {
                b.AddDiagnosticEventListener(recorder);
                AddInvalidReplyDestination(b);
            });
        await PublishScheduledAsync(env.Provider, s_start.AddMinutes(5), "dropped");
        await PublishScheduledAsync(env.Provider, s_start.AddMinutes(10), "delivered");

        // act
        // the worker takes the entries in order, so the second release follows the failed send.
        time.Advance(TimeSpan.FromMinutes(11));
        await recorder.WaitAsync(Acknowledged, 1, TestContext.Current.CancellationToken);

        // assert
        Assert.Single(recorder.Of(TransportFailed));
        Assert.Equal(2, recorder.Of(ScheduleReleased).Count);
        Assert.Empty(recorder.Of(Discarded));
    }

    [Fact]
    public async Task ScheduledMessage_Should_ReachEverySubscriber_When_Published()
    {
        // arrange
        var recorder = new MessageRecorder();
        var time = new FakeTimeProvider(s_start);
        await using var env = await CreateBusAsync(
            recorder,
            time,
            b => b.AddEventHandler<SecondScheduledPingHandler>());
        await PublishScheduledAsync(env.Provider, s_start.AddMinutes(10));

        // act
        time.Advance(TimeSpan.FromMinutes(11));
        var delivered = await recorder.WaitAsync(s_deliveryTimeout, expectedCount: 2);

        // assert
        Assert.True(delivered, "Both subscribers should receive the scheduled message");
        Assert.Equal(
            [nameof(ScheduledPing), nameof(SecondScheduledPingHandler)],
            recorder.Messages.Select(m => m as string ?? m.GetType().Name).Order());
    }

    [Fact]
    public async Task ScheduledReply_Should_ReachTheRequester_When_DueTimeReached()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var time = new FakeTimeProvider(s_start);
        await using var env = await CreateBusAsync(
            new MessageRecorder(),
            time,
            b =>
            {
                b.AddDiagnosticEventListener(recorder);
                b.AddRequestHandler<ScheduledQueryHandler>();
                ScheduleReplies(b, s_start.AddMinutes(1));
            });
        using var scope = env.Provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var request = bus
            .RequestAsync(new ScheduledQuery(), TestContext.Current.CancellationToken)
            .AsTask();
        await recorder.WaitAsync(Scheduled, 1, TestContext.Current.CancellationToken);

        // act
        time.Advance(TimeSpan.FromMinutes(1));
        var response = await request.WaitAsync(s_deliveryTimeout, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("answer", response.Text);
    }

    [Fact]
    public async Task ScheduledFault_Should_ReachTheRequester_When_DueTimeReached()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var time = new FakeTimeProvider(s_start);
        await using var env = await CreateBusAsync(
            new MessageRecorder(),
            time,
            b =>
            {
                b.AddDiagnosticEventListener(recorder);
                b.AddRequestHandler<FailingScheduledQueryHandler>();
                ScheduleReplies(b, s_start.AddMinutes(1));
            });
        using var scope = env.Provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var request = bus
            .RequestAsync(new ScheduledQuery(), TestContext.Current.CancellationToken)
            .AsTask();
        await recorder.WaitAsync(Scheduled, 1, TestContext.Current.CancellationToken);

        // act
        time.Advance(TimeSpan.FromMinutes(1));
        var error = await Record.ExceptionAsync(
            () => request.WaitAsync(s_deliveryTimeout, TestContext.Current.CancellationToken));

        // assert
        Assert.IsType<RemoteErrorException>(error);
    }

    [Fact]
    public async Task Redelivery_Should_ReachTheFailedQueueOnly_When_AReplyWasSentToATopic()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var time = new FakeTimeProvider(s_start);
        await using var env = await CreateBusAsync(
            new MessageRecorder(),
            time,
            b =>
            {
                b.AddDiagnosticEventListener(recorder);
                b.Services.AddSingleton(new TransportContractTests.FailureBudget(1));
                b.AddResilience(p => p
                        .On<InvalidOperationException>()
                        .Redeliver([TimeSpan.FromSeconds(1)]))
                    .AddEventHandler<FlakyScheduledPingHandler>();
            });
        var runtime = (MessagingRuntime)env.Provider.GetRequiredService<IMessagingRuntime>();
        var publish = (InMemoryDispatchEndpoint)runtime.GetPublishEndpoint(
            runtime.GetMessageType(typeof(ScheduledPing)));
        var topic = new Uri($"memory:///t/{publish.Topic!.Name}");
        using var scope = env.Provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.ReplyAsync(
            new ScheduledPing { Text = "reply" },
            new ReplyOptions { ReplyAddress = topic },
            TestContext.Current.CancellationToken);
        await recorder.WaitAsync(Redelivered, 1, TestContext.Current.CancellationToken);
        var redelivered = recorder.Of(Redelivered).Single();
        time.Advance(redelivered.DueTime!.Value - time.GetUtcNow());
        // A send that the scheduler released has reported every copy once it is sent.
        await recorder.WaitAsync(
            facts => facts.Count(f => f.Kind == Acknowledged) >= 3
                && facts.Count(f => f.Kind == TransportSent)
                > facts.Count(f => f.Kind == ScheduleReleased),
            TestContext.Current.CancellationToken);

        // assert
        var enqueued = recorder.Of(Enqueued);
        var failed = enqueued.Single(f => f.DeliveryId == redelivered.DeliveryId);
        Assert.Equal(3, enqueued.Count);
        Assert.Equal(2, enqueued.Count(f => f.Queue == failed.Queue));
    }

    private static ActivityListener ListenToSchedulerSend(string traceId, Action onStarted)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Mocha",
            Sample = (ref ActivityCreationOptions<ActivityContext> _)
                => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = activity =>
            {
                if (activity.OperationName == "scheduler send"
                    && activity.TraceId.ToHexString() == traceId)
                {
                    onStarted();
                }
            }
        };
        ActivitySource.AddActivityListener(listener);

        return listener;
    }

    private static void AddTraceparent(IMessageBusHostBuilder builder, string traceId)
    {
        builder.ConfigureMessageBus(bus =>
            bus.UseDispatch(
                new DispatchMiddlewareConfiguration(
                    (_, next) => context =>
                    {
                        context.Headers.Set(
                            MessageHeaders.Traceparent.Key,
                            $"00-{traceId}-b7ad6b7169203331-01");

                        return next(context);
                    },
                    "SetTraceparent"),
                before: "Scheduling"));
    }

    private static void AddUnresolvableDestination(IMessageBusHostBuilder builder)
    {
        builder.ConfigureMessageBus(bus =>
            bus.UseDispatch(
                new DispatchMiddlewareConfiguration(
                    (_, next) => context =>
                    {
                        if (context.Message is ScheduledPing { Text: "dropped" })
                        {
                            context.Endpoint = context.Transport.ReplyDispatchEndpoint!;
                            context.Envelope = new MessageEnvelope(context.Envelope!)
                            {
                                DestinationAddress = "unresolvable"
                            };
                        }

                        return next(context);
                    },
                    "UnresolvableDestination")));
    }

    private static async Task PublishScheduledAsync(
        IServiceProvider provider,
        DateTimeOffset when,
        string text = "ping")
    {
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(
            new ScheduledPing { Text = text },
            new PublishOptions { ScheduledTime = when },
            TestContext.Current.CancellationToken);
    }

    private static async Task<string> ScheduleCancellableAsync(IServiceProvider provider, DateTimeOffset when)
    {
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var result = await bus.SchedulePublishAsync(
            new ScheduledPing { Text = "ping" },
            when,
            TestContext.Current.CancellationToken);

        return result.Token!;
    }

    private static async Task<TestEnvironment> CreateBusAsync(
        MessageRecorder recorder,
        FakeTimeProvider time,
        Action<IMessageBusHostBuilder>? configure = null,
        Action<IInMemoryMessagingTransportDescriptor>? configureTransport = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(recorder);
        services.AddLogging();
        services.AddSingleton<TimeProvider>(time);

        var builder = services.AddMessageBus();
        builder.AddEventHandler<ScheduledPingHandler>();
        builder.AddInMemory(t => configureTransport?.Invoke(t));
        configure?.Invoke(builder);

        var provider = services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(TestContext.Current.CancellationToken);

        var hostedServices = provider.GetServices<IHostedService>().ToList();
        foreach (var svc in hostedServices)
        {
            await svc.StartAsync(TestContext.Current.CancellationToken);
        }

        return new TestEnvironment(provider, hostedServices);
    }

    private static void AddInvalidReplyDestination(IMessageBusHostBuilder builder)
    {
        builder.ConfigureMessageBus(bus =>
            bus.UseDispatch(
                new DispatchMiddlewareConfiguration(
                    (_, next) => context =>
                    {
                        if (context.Message is ScheduledPing { Text: "dropped" })
                        {
                            context.Endpoint = context.Transport.ReplyDispatchEndpoint!;
                            context.Envelope = new MessageEnvelope(context.Envelope!)
                            {
                                DestinationAddress = "memory://localhost/q/missing"
                            };
                        }

                        return next(context);
                    },
                    "InvalidReplyDestination")));
    }

    private static void ScheduleReplies(IMessageBusHostBuilder builder, DateTimeOffset scheduledTime)
    {
        builder.ConfigureMessageBus(bus =>
            bus.UseDispatch(
                new DispatchMiddlewareConfiguration(
                    (_, next) => context =>
                    {
                        if (context.Headers.IsReplyOrFault())
                        {
                            context.ScheduledTime = scheduledTime;
                        }

                        return next(context);
                    },
                    "ScheduleReplies"),
                before: "Scheduling"));
    }

    private static DispatchMiddlewareConfiguration CreateCallRecorder(string name, ConcurrentQueue<string> calls)
        => new(
            (_, next) => context =>
            {
                calls.Enqueue(name);
                return next(context);
            },
            name);

    public sealed class ScheduledPing
    {
        public required string Text { get; init; }
    }

    public sealed class ScheduledCommand
    {
        public required string Text { get; init; }
    }

    public sealed class ScheduledCommandHandler(MessageRecorder recorder) : IEventRequestHandler<ScheduledCommand>
    {
        public ValueTask HandleAsync(ScheduledCommand message, CancellationToken cancellationToken)
        {
            recorder.Record(message);

            return default;
        }
    }

    public sealed class ScheduledPingHandler(MessageRecorder recorder) : IEventHandler<ScheduledPing>
    {
        public ValueTask HandleAsync(ScheduledPing message, CancellationToken cancellationToken)
        {
            recorder.Record(message);

            return default;
        }
    }

    public sealed class SecondScheduledPingHandler(MessageRecorder recorder)
        : IEventHandler<ScheduledPing>
    {
        public ValueTask HandleAsync(ScheduledPing message, CancellationToken cancellationToken)
        {
            recorder.Record(nameof(SecondScheduledPingHandler));

            return default;
        }
    }

    public sealed class FlakyScheduledPingHandler(TransportContractTests.FailureBudget budget)
        : IEventHandler<ScheduledPing>
    {
        public ValueTask HandleAsync(ScheduledPing message, CancellationToken cancellationToken)
            => budget.TryConsume()
                ? throw new InvalidOperationException("The handler failed.")
                : default;
    }

    public sealed class ScheduledQuery : IEventRequest<ScheduledAnswer>;

    public sealed class ScheduledAnswer
    {
        public required string Text { get; init; }
    }

    public sealed class ScheduledQueryHandler
        : IEventRequestHandler<ScheduledQuery, ScheduledAnswer>
    {
        public ValueTask<ScheduledAnswer> HandleAsync(
            ScheduledQuery request,
            CancellationToken cancellationToken)
            => new(new ScheduledAnswer { Text = "answer" });
    }

    public sealed class FailingScheduledQueryHandler
        : IEventRequestHandler<ScheduledQuery, ScheduledAnswer>
    {
        public ValueTask<ScheduledAnswer> HandleAsync(
            ScheduledQuery request,
            CancellationToken cancellationToken)
            => throw new InvalidOperationException("The handler failed.");
    }

    private sealed class OnTransportSending(Action sending)
        : MessagingDiagnosticEventListener
        , IMessageDeliveryObserver
    {
        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == TransportSending)
            {
                sending();
            }
        }
    }

    private sealed class TestEnvironment(ServiceProvider provider, List<IHostedService> hostedServices)
        : IAsyncDisposable
    {
        public ServiceProvider Provider => provider;

        public async ValueTask DisposeAsync()
        {
            // Stop hosted services in reverse registration order, matching IHost shutdown, so the
            // scheduled message worker stops before the messaging runtime it dispatches through.
            for (var i = hostedServices.Count - 1; i >= 0; i--)
            {
                await hostedServices[i].StopAsync(default);
            }

            await provider.DisposeAsync();
        }
    }
}
