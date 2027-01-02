using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.ObjectPool;
using Microsoft.Extensions.Primitives;
using Mocha.Features;
using Mocha.Middlewares;
using Mocha.Transport.InMemory;

namespace Mocha.Tests.Middlewares.Receive;

/// <summary>
/// Tests for <see cref="ReceiveDeadLetterMiddleware"/>.
/// </summary>
public sealed class ReceiveDeadLetterMiddlewareTests : ReceiveMiddlewareTestBase
{
    [Fact]
    public async Task InvokeAsync_Should_CallNext_When_Invoked()
    {
        // arrange
        var tracker = new InvocationTracker();
        var (middleware, _) = CreateMiddleware();
        var context = new StubReceiveContext { Services = CreateServices(), Runtime = new StubMessagingRuntime() };
        var next = CreateTrackingDelegate(tracker);

        // act
        await middleware.InvokeAsync(context, next);

        // assert
        Assert.True(tracker.WasInvoked);
    }

    [Fact]
    public async Task InvokeAsync_Should_CatchException_And_NotPropagate()
    {
        // arrange
        var (middleware, _) = CreateMiddleware();
        var context = new StubReceiveContext { Services = CreateServices(), Runtime = new StubMessagingRuntime() };
        var next = CreateThrowingDelegate(new InvalidOperationException("boom"));

        // act - dead letter's job IS to swallow handler exceptions and route to
        // the error endpoint, so "did not throw" is the primary assertion.
        await middleware.InvokeAsync(context, next);

        // assert - the middleware must also mark the message as consumed
        // so downstream middleware does not re-process it.
        var feature = context.Features.GetOrSet<ReceiveConsumerFeature>();
        Assert.True(feature.MessageConsumed);
    }

    [Fact]
    public async Task InvokeAsync_Should_SkipDeadLetter_When_MessageConsumed()
    {
        // arrange
        var (middleware, pools) = CreateMiddleware();
        var context = new StubReceiveContext { Services = CreateServices(), Runtime = new StubMessagingRuntime() };
        var next = CreateConsumingDelegate();

        // act
        await middleware.InvokeAsync(context, next);

        // assert - pool should not have been accessed
        Assert.Equal(0, pools.GetCount);
    }

    [Fact]
    public async Task InvokeAsync_Should_DispatchToSkippedEndpoint_When_MessageNotConsumed()
    {
        // arrange
        var executed = false;
        var (middleware, _) = CreateMiddleware(onExecute: _ =>
        {
            executed = true;
            return ValueTask.CompletedTask;
        });
        var context = new StubReceiveContext
        {
            Services = CreateServices(),
            Runtime = new StubMessagingRuntime(),
            Envelope = CreateEnvelope()
        };
        var next = CreatePassthroughDelegate();

        // act
        await middleware.InvokeAsync(context, next);

        // assert
        Assert.True(executed);
    }

    [Fact]
    public async Task Create_Should_DispatchToSkippedEndpoint_When_SkippedEndpointConfigured()
    {
        // arrange
        var faultExecuted = false;
        var skippedExecuted = false;
        var transport = new StubTransport();
        SetTransportOptions(transport, new StubTransportOptions());
        var receiveEndpoint = new StubReceiveEndpoint(transport);
        var faultEndpoint = CreateDispatchEndpoint(transport, _ =>
        {
            faultExecuted = true;
            return ValueTask.CompletedTask;
        });
        var skippedEndpoint = CreateDispatchEndpoint(transport, _ =>
        {
            skippedExecuted = true;
            return ValueTask.CompletedTask;
        });
        receiveEndpoint.Features.GetOrSet<ReceiveFaultEndpointFeature>().Endpoint = faultEndpoint;
        receiveEndpoint.Features.GetOrSet<ReceiveSkippedEndpointFeature>().Endpoint = skippedEndpoint;
        var pools = new MockMessagingPools(new DispatchContext());
        var services = CreateServices(s => s.AddSingleton<IMessagingPools>(pools));
        var middleware = ReceiveDeadLetterMiddleware.Create().Middleware(
            new ReceiveMiddlewareFactoryContext
            {
                Services = services,
                Endpoint = receiveEndpoint,
                Transport = transport
            },
            CreatePassthroughDelegate());
        var context = new StubReceiveContext
        {
            Services = services,
            Runtime = new StubMessagingRuntime(),
            Endpoint = receiveEndpoint,
            Envelope = CreateEnvelope()
        };

        // act
        await middleware(context);

        // assert
        Assert.True(skippedExecuted);
        Assert.False(faultExecuted);
    }

    [Fact]
    public async Task Create_Should_DispatchToFaultEndpoint_When_SkippedEndpointNotConfigured()
    {
        // arrange
        var faultExecuted = false;
        var transport = new StubTransport();
        SetTransportOptions(transport, new StubTransportOptions());
        var receiveEndpoint = new StubReceiveEndpoint(transport);
        var feature = receiveEndpoint.Features.GetOrSet<ReceiveFaultEndpointFeature>();
        feature.Endpoint = CreateDispatchEndpoint(transport, _ =>
        {
            faultExecuted = true;
            return ValueTask.CompletedTask;
        });
        var pools = new MockMessagingPools(new DispatchContext());
        var services = CreateServices(s => s.AddSingleton<IMessagingPools>(pools));
        var middlewareFactory = ReceiveDeadLetterMiddleware.Create().Middleware;
        var middleware = middlewareFactory(
            new ReceiveMiddlewareFactoryContext
            {
                Services = services,
                Endpoint = receiveEndpoint,
                Transport = transport
            },
            CreatePassthroughDelegate());
        var context = new StubReceiveContext
        {
            Services = services,
            Runtime = new StubMessagingRuntime(),
            Endpoint = receiveEndpoint,
            Envelope = CreateEnvelope()
        };

        // act
        await middleware(context);

        // assert
        Assert.True(faultExecuted);
    }

    [Fact]
    public async Task InvokeAsync_Should_CopyEnvelopeToDispatchContext()
    {
        // arrange
        var envelope = CreateEnvelope(messageId: "envelope-1");
        MessageEnvelope? capturedEnvelope = null;
        var (middleware, _) = CreateMiddleware(onExecute: ctx =>
        {
            capturedEnvelope = ctx.Envelope;
            return ValueTask.CompletedTask;
        });
        var context = new StubReceiveContext
        {
            Services = CreateServices(),
            Runtime = new StubMessagingRuntime(),
            Envelope = envelope
        };
        var next = CreatePassthroughDelegate();

        // act
        await middleware.InvokeAsync(context, next);

        // assert
        Assert.NotNull(capturedEnvelope);
        Assert.Same(envelope, capturedEnvelope);
    }

    [Fact]
    public async Task ReceiveDeadLetterMiddleware_Should_BeNoOp_When_SkippedEndpointIsNull()
    {
        // arrange - no skipped-endpoint convention is registered, so SkippedEndpoint is null
        // on every receive endpoint and Create() must short-circuit to next. Send a message of
        // an unmatched type directly to the receive endpoint's queue: it arrives at the pipeline
        // but no consumer matches. With the dead-letter MW absent, the message must simply pass
        // through without being re-routed and the call must not throw.
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusWithUnmatchedRouteAsync(
            b => b.Services.AddSingleton(recorder),
            registerSkippedConvention: false);

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act - this must not throw despite no consumer matching.
        await bus.SendAsync(
            new UnmatchedDeadLetterEvent { Id = "noop-1" },
            new SendOptions { Endpoint = new Uri($"{InMemorySchema}:q/{NoopEndpointQueue}") },
            CancellationToken.None);

        // assert - no _skipped queue exists; the short-circuit kept the DeadLetter MW out of the pipeline.
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        var transport = runtime.Transports.OfType<InMemoryMessagingTransport>().Single();
        var topology = (InMemoryMessagingTopology)transport.Topology;
        Assert.DoesNotContain(topology.Queues, q => q.Name.EndsWith("_skipped"));
        Assert.Empty(recorder.Messages);
    }

    [Fact]
    public async Task ReceiveDeadLetterMiddleware_Should_ForwardToSkippedEndpoint_When_NoConsumerMatched()
    {
        // arrange - configure an endpoint that handles only DeadLetterTestEvent and a skipped
        // convention. Send a message of an unrelated type directly to the queue. The receive
        // endpoint's pipeline runs, RoutingMiddleware finds no consumers, and the dead-letter MW
        // must forward the envelope to the skipped endpoint.
        var recorder = new MessageRecorder();
        var deliveries = new DeliveryRecorder();
        await using var provider = await CreateBusWithUnmatchedRouteAsync(
            b =>
            {
                b.Services.AddSingleton(recorder);
                b.AddDiagnosticEventListener(deliveries);
            },
            registerSkippedConvention: true);

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.SendAsync(
            new UnmatchedDeadLetterEvent { Id = "skipped-1" },
            new SendOptions { Endpoint = new Uri($"{InMemorySchema}:q/{NoopEndpointQueue}") },
            CancellationToken.None);
        await deliveries.WaitAsync(
            MessageDeliveryKind.Skipped,
            1,
            TestContext.Current.CancellationToken);

        // assert - one message lands on the skipped queue with the original message type intact.
        var skippedQueue = GetSkippedQueue(provider);
        var items = await ConsumeFromQueueAsync(skippedQueue, expectedCount: 1);

        var envelope = Assert.Single(items);
        Assert.NotNull(envelope.MessageType);
        // The default naming convention emits identities like
        // "urn:message:<kebab-namespace>:<kebab-typename>" so search for the kebab-cased name.
        Assert.Contains("unmatched-dead-letter-event", envelope.MessageType);
        Assert.Empty(recorder.Messages);
        Assert.Equal(
            [MessageDeliveryKind.NoConsumerMatched, MessageDeliveryKind.Skipped],
            deliveries
                .Of(MessageDeliveryKind.NoConsumerMatched, MessageDeliveryKind.Skipped)
                .Select(f => f.Kind));
    }

    [Fact]
    public async Task ReportDelivery_Should_ReportNoConsumerMatched_When_EndpointHasNoSideQueue()
    {
        // arrange
        var trace = new ReceiveTrace();
        await using var provider = await CreateBusWithUnmatchedRouteAsync(
            b =>
            {
                b.Services.AddSingleton(new MessageRecorder());
                b.AddDiagnosticEventListener(trace);
            },
            registerSkippedConvention: false);

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.SendAsync(
            new UnmatchedDeadLetterEvent { Id = "no-side-queue-1" },
            new SendOptions { Endpoint = new Uri($"{InMemorySchema}:q/{NoopEndpointQueue}") },
            CancellationToken.None);
        await trace.Acknowledged.WaitAsync(Timeout, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(["NoConsumerMatched", "ReceiveEnded", "Acknowledged"], trace.Entries);
        var reported = Assert.Single(trace.Unmatched);
        Assert.Equal(
            (true, true, true),
            (reported.Context is not null, reported.Host is not null, reported.DeliveryId is not null));
        Assert.Equal(
            (null, null, null),
            (reported.Consumer, reported.Attempt, reported.Exception));
    }

    [Fact]
    public async Task ReportDelivery_Should_ReportOnlySkipped_When_ErrorQueueCannotBeReached()
    {
        // arrange
        var deliveries = new DeliveryRecorder();
        var services = new ServiceCollection();
        var builder = services.AddMessageBus();
        builder.AddEventHandler<DeadLetterThrowingEventHandler>();
        builder.AddDiagnosticEventListener(deliveries);
        builder.ConfigureMessageBus(b => b.UseDispatch(CreateFailingErrorQueueMiddleware()));
        builder.AddInMemory(d =>
        {
            d.AddConvention(new TestErrorEndpointConvention());
            d.AddConvention(new TestSkippedEndpointConvention());
        });
        await using var provider = services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(CancellationToken.None);
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new DeadLetterTestEvent { Id = "unreachable-1" }, CancellationToken.None);
        await deliveries.WaitAsync(
            MessageDeliveryKind.Acknowledged,
            1,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            [MessageDeliveryKind.Skipped, MessageDeliveryKind.Acknowledged],
            ReceiveDecisions(deliveries));
    }

    [Fact]
    public async Task ReportDelivery_Should_ReportOnlyExpired_When_UnmatchedMessageIsExpired()
    {
        // arrange
        var deliveries = new DeliveryRecorder();
        await using var provider = await CreateBusWithUnmatchedRouteAsync(
            b =>
            {
                b.Services.AddSingleton(new MessageRecorder());
                b.AddDiagnosticEventListener(deliveries);
            },
            registerSkippedConvention: true);

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.SendAsync(
            new UnmatchedDeadLetterEvent { Id = "expired-1" },
            new SendOptions
            {
                Endpoint = new Uri($"{InMemorySchema}:q/{NoopEndpointQueue}"),
                ExpirationTime = DateTimeOffset.UtcNow.AddMinutes(-1)
            },
            CancellationToken.None);
        await deliveries.WaitAsync(
            MessageDeliveryKind.Acknowledged,
            1,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            [MessageDeliveryKind.Expired, MessageDeliveryKind.Acknowledged],
            ReceiveDecisions(deliveries));
    }

    [Fact]
    public async Task ReportDelivery_Should_NotReportNoConsumerMatched_When_ReplyHasNoPendingRequest()
    {
        // arrange
        var deliveries = new DeliveryRecorder();
        await using var provider = await CreateBusWithUnmatchedRouteAsync(
            b =>
            {
                b.Services.AddSingleton(new MessageRecorder());
                b.AddDiagnosticEventListener(deliveries);
            },
            registerSkippedConvention: false);
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        var replyEndpoint =
            (InMemoryReceiveEndpoint)runtime.Transports.Single().ReplyReceiveEndpoint!;
        var replyQueue = new Uri($"{InMemorySchema}:q/{replyEndpoint.Queue.Name}");

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.SendAsync(
            new UnmatchedDeadLetterEvent { Id = "late-reply-1" },
            new SendOptions { Endpoint = replyQueue },
            CancellationToken.None);
        await deliveries.WaitAsync(
            MessageDeliveryKind.Acknowledged,
            1,
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal([MessageDeliveryKind.Acknowledged], ReceiveDecisions(deliveries));
    }

    private const string InMemorySchema = InMemoryTransportConfiguration.DefaultSchema;
    private const string NoopEndpointQueue = "noop-endpoint";

    private static async Task<ServiceProvider> CreateBusWithUnmatchedRouteAsync(
        Action<IMessageBusHostBuilder> configure,
        bool registerSkippedConvention)
    {
        var services = new ServiceCollection();
        var builder = services.AddMessageBus();
        builder.AddEventHandler<DeadLetterTestEventHandler>();
        configure(builder);

        builder.AddInMemory(d =>
        {
            d.Endpoint(NoopEndpointQueue).Handler<DeadLetterTestEventHandler>();

            if (registerSkippedConvention)
            {
                d.AddConvention(new TestSkippedEndpointConvention());
            }
        });

        var provider = services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(CancellationToken.None);
        return provider;
    }

    [Fact]
    public async Task InvokeAsync_Should_SetMessageConsumed_After_DeadLetterDispatch()
    {
        // arrange
        var (middleware, _) = CreateMiddleware();
        var context = new StubReceiveContext
        {
            Services = CreateServices(),
            Runtime = new StubMessagingRuntime(),
            Envelope = CreateEnvelope()
        };
        var next = CreatePassthroughDelegate();

        // act
        await middleware.InvokeAsync(context, next);

        // assert
        var feature = context.Features.GetOrSet<ReceiveConsumerFeature>();
        Assert.True(feature.MessageConsumed);
    }

    [Fact]
    public async Task InvokeAsync_Should_ReturnDispatchContextToPool()
    {
        // arrange
        var (middleware, pools) = CreateMiddleware();
        var context = new StubReceiveContext
        {
            Services = CreateServices(),
            Runtime = new StubMessagingRuntime(),
            Envelope = CreateEnvelope()
        };
        var next = CreatePassthroughDelegate();

        // act
        await middleware.InvokeAsync(context, next);

        // assert
        Assert.Equal(1, pools.GetCount);
        Assert.Equal(1, pools.ReturnCount);
    }

    [Fact]
    public async Task InvokeAsync_Should_ReturnDispatchContextToPool_When_ExecuteAsyncThrows()
    {
        // arrange
        var (middleware, pools) = CreateMiddleware(onExecute: _ =>
            throw new InvalidOperationException("dispatch failure")
        );
        var context = new StubReceiveContext
        {
            Services = CreateServices(),
            Runtime = new StubMessagingRuntime(),
            Envelope = CreateEnvelope()
        };
        var next = CreatePassthroughDelegate();

        // act & assert - the exception from ExecuteAsync propagates
        await Assert.ThrowsAsync<InvalidOperationException>(() => middleware.InvokeAsync(context, next).AsTask());

        // assert - pool Return was still called (finally block)
        Assert.Equal(1, pools.GetCount);
        Assert.Equal(1, pools.ReturnCount);
    }

    [Fact]
    public async Task InvokeAsync_Should_DeliverMessage_When_HandlerRegistered()
    {
        // arrange
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(recorder);
            b.AddEventHandler<DeadLetterTestEventHandler>();
        });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new DeadLetterTestEvent { Id = "normal-1" }, CancellationToken.None);

        // assert
        Assert.True(await recorder.WaitAsync(Timeout), "Handler should be called for a normal message");

        var message = Assert.Single(recorder.Messages);
        var evt = Assert.IsType<DeadLetterTestEvent>(message);
        Assert.Equal("normal-1", evt.Id);
    }

    [Fact]
    public async Task InvokeAsync_Should_NotInterfereWithHandler_When_MessageConsumedSuccessfully()
    {
        // arrange
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(recorder);
            b.AddEventHandler<DeadLetterTestEventHandler>();
        });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act - publish two messages in sequence
        await bus.PublishAsync(new DeadLetterTestEvent { Id = "consumed-1" }, CancellationToken.None);
        await bus.PublishAsync(new DeadLetterTestEvent { Id = "consumed-2" }, CancellationToken.None);

        // assert - both messages should be received by the handler
        Assert.True(
            await recorder.WaitAsync(Timeout, expectedCount: 2),
            "Handler should receive both messages without dead letter interference");

        Assert.Equal(2, recorder.Messages.Count);
        var ids = recorder.Messages.Cast<DeadLetterTestEvent>().Select(e => e.Id).ToList();
        Assert.Contains("consumed-1", ids);
        Assert.Contains("consumed-2", ids);
    }

    [Fact]
    public async Task InvokeAsync_Should_CatchException_When_HandlerThrows()
    {
        // arrange
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(recorder);
            b.AddEventHandler<DeadLetterThrowingEventHandler>();
        });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act - publish a message whose handler throws; dead letter catches it
        await bus.PublishAsync(new DeadLetterTestEvent { Id = "throws-1" }, CancellationToken.None);

        // No deterministic signal for a swallowed exception; let the fault settle
        // so the message is routed to the error endpoint.
        await Task.Delay(500, TestContext.Current.CancellationToken);

        // assert - the recorder should NOT have the message because the handler threw
        // before it could record. Dead letter middleware catches the exception silently.
        Assert.Empty(recorder.Messages);
    }

    [Fact]
    public async Task InvokeAsync_Should_StillProcessNextMessage_When_PreviousHandlerThrew()
    {
        // arrange
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(recorder);
            b.Services.AddSingleton<DeadLetterConditionalThrowHandler>();
            b.AddEventHandler<DeadLetterConditionalThrowHandler>();
        });

        var handler = provider.GetRequiredService<DeadLetterConditionalThrowHandler>();
        handler.ThrowForIds.Add("fail-1");

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act - first message throws, second should succeed
        await bus.PublishAsync(new DeadLetterTestEvent { Id = "fail-1" }, CancellationToken.None);

        // Let the fault propagate before publishing the next message -
        // no deterministic signal for a swallowed exception.
        await Task.Delay(200, TestContext.Current.CancellationToken);

        await bus.PublishAsync(new DeadLetterTestEvent { Id = "success-1" }, CancellationToken.None);

        // assert - only the successful message should be recorded
        Assert.True(
            await recorder.WaitAsync(Timeout),
            "Handler should still process subsequent messages after a failure");

        var recorded = Assert.Single(recorder.Messages);
        Assert.Equal("success-1", ((DeadLetterTestEvent)recorded).Id);
    }

    [Fact]
    public async Task InvokeAsync_Should_RecordOnlySuccessful_When_MixedSuccessAndFailure()
    {
        // arrange
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(recorder);
            b.Services.AddSingleton<DeadLetterConditionalThrowHandler>();
            b.AddEventHandler<DeadLetterConditionalThrowHandler>();
        });

        var handler = provider.GetRequiredService<DeadLetterConditionalThrowHandler>();
        handler.ThrowForIds.Add("bad-1");
        handler.ThrowForIds.Add("bad-3");

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act - publish 5 messages, 2 will fail (bad-1, bad-3)
        await bus.PublishAsync(new DeadLetterTestEvent { Id = "good-1" }, CancellationToken.None);
        await bus.PublishAsync(new DeadLetterTestEvent { Id = "bad-1" }, CancellationToken.None);
        await bus.PublishAsync(new DeadLetterTestEvent { Id = "good-2" }, CancellationToken.None);
        await bus.PublishAsync(new DeadLetterTestEvent { Id = "bad-3" }, CancellationToken.None);
        await bus.PublishAsync(new DeadLetterTestEvent { Id = "good-3" }, CancellationToken.None);

        // assert - only the 3 successful messages should be recorded
        Assert.True(
            await recorder.WaitAsync(Timeout, expectedCount: 3),
            "Should receive exactly 3 successful messages");

        // Negative wait: confirm no extra messages arrive after the expected 3.
        await Task.Delay(200, TestContext.Current.CancellationToken);

        Assert.Equal(3, recorder.Messages.Count);
        var ids = recorder.Messages.Cast<DeadLetterTestEvent>().Select(e => e.Id).OrderBy(id => id).ToList();
        Assert.Contains("good-1", ids);
        Assert.Contains("good-2", ids);
        Assert.Contains("good-3", ids);
        Assert.DoesNotContain("bad-1", ids);
        Assert.DoesNotContain("bad-3", ids);
    }

    [Fact]
    public async Task InvokeAsync_Should_DeliverToErrorEndpoint_When_HandlerThrows()
    {
        // arrange - with an error endpoint convention, the fault middleware (inside
        // the dead letter) sends faulted messages to the error queue. Dead letter
        // sees MessageConsumed = true and does not re-forward.
        await using var provider = await CreateBusWithErrorEndpointAsync(b =>
            b.AddEventHandler<DeadLetterThrowingEventHandler>());

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new DeadLetterTestEvent { Id = "dl-err-1" }, CancellationToken.None);

        // assert - one message on the error queue with fault headers
        var errorQueue = GetErrorQueue(provider);
        var items = await ConsumeFromQueueAsync(errorQueue, expectedCount: 1);

        var envelope = Assert.Single(items);
        Assert.Equal(MessageKind.Fault, envelope.Headers!.Get(MessageHeaders.MessageKind));
        Assert.Contains("InvalidOperationException", envelope.Headers!.Get(MessageHeaders.Fault.ExceptionType));
    }

    [Fact]
    public async Task InvokeAsync_Should_DeliverAllFaultsToErrorEndpoint_When_MultipleHandlersThrow()
    {
        // arrange
        await using var provider = await CreateBusWithErrorEndpointAsync(b =>
            b.AddEventHandler<DeadLetterThrowingEventHandler>());

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        for (var i = 0; i < 3; i++)
        {
            await bus.PublishAsync(new DeadLetterTestEvent { Id = $"dl-multi-{i}" }, CancellationToken.None);
        }

        // assert
        var errorQueue = GetErrorQueue(provider);
        var items = await ConsumeFromQueueAsync(errorQueue, expectedCount: 3);

        Assert.Equal(3, items.Count);
        Assert.All(
            items,
            envelope =>
                Assert.Equal(MessageKind.Fault, envelope.Headers!.Get(MessageHeaders.MessageKind)));
    }

    [Fact]
    public async Task InvokeAsync_Should_OnlyDeliverFaults_When_MixedSuccessAndFailure()
    {
        // arrange
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusWithErrorEndpointAsync(b =>
        {
            b.Services.AddSingleton(recorder);
            b.Services.AddSingleton<DeadLetterConditionalThrowHandler>();
            b.AddEventHandler<DeadLetterConditionalThrowHandler>();
        });

        var handler = provider.GetRequiredService<DeadLetterConditionalThrowHandler>();
        handler.ThrowForIds.Add("dl-fail-1");
        handler.ThrowForIds.Add("dl-fail-2");

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act - 5 messages: 3 succeed, 2 fail
        await bus.PublishAsync(new DeadLetterTestEvent { Id = "dl-ok-1" }, CancellationToken.None);
        await bus.PublishAsync(new DeadLetterTestEvent { Id = "dl-fail-1" }, CancellationToken.None);
        await bus.PublishAsync(new DeadLetterTestEvent { Id = "dl-ok-2" }, CancellationToken.None);
        await bus.PublishAsync(new DeadLetterTestEvent { Id = "dl-fail-2" }, CancellationToken.None);
        await bus.PublishAsync(new DeadLetterTestEvent { Id = "dl-ok-3" }, CancellationToken.None);

        // assert - 3 successes recorded by handler
        Assert.True(
            await recorder.WaitAsync(Timeout, expectedCount: 3),
            "Should receive exactly 3 successful messages");
        Assert.Equal(3, recorder.Messages.Count);

        // assert - 2 faults on error queue
        var errorQueue = GetErrorQueue(provider);
        var items = await ConsumeFromQueueAsync(errorQueue, expectedCount: 2);

        Assert.Equal(2, items.Count);
        Assert.All(
            items,
            envelope =>
                Assert.Equal(MessageKind.Fault, envelope.Headers!.Get(MessageHeaders.MessageKind)));
    }

    private static async Task<ServiceProvider> CreateBusWithErrorEndpointAsync(Action<IMessageBusHostBuilder> configure)
    {
        var services = new ServiceCollection();
        var builder = services.AddMessageBus();
        configure(builder);
        builder.AddInMemory(d => d.AddConvention(new TestErrorEndpointConvention()));

        var provider = services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(CancellationToken.None);
        return provider;
    }

    private static IEnumerable<MessageDeliveryKind> ReceiveDecisions(DeliveryRecorder deliveries)
        => deliveries
            .Of(
                MessageDeliveryKind.NoConsumerMatched,
                MessageDeliveryKind.Expired,
                MessageDeliveryKind.Skipped,
                MessageDeliveryKind.Acknowledged)
            .Select(f => f.Kind);

    private static DispatchMiddlewareConfiguration CreateFailingErrorQueueMiddleware()
        => new(
            static (context, next) => context.Endpoint.Name.EndsWith("_error")
                ? _ => throw new InvalidOperationException("The error queue cannot be reached.")
                : next,
            "failing-error-queue");

    private static InMemoryQueue GetErrorQueue(ServiceProvider provider)
    {
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        var transport = runtime.Transports.OfType<InMemoryMessagingTransport>().Single();
        var topology = (InMemoryMessagingTopology)transport.Topology;
        return topology.Queues.First(q => q.Name.EndsWith("_error"));
    }

    private static InMemoryQueue GetSkippedQueue(ServiceProvider provider)
    {
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        var transport = runtime.Transports.OfType<InMemoryMessagingTransport>().Single();
        var topology = (InMemoryMessagingTopology)transport.Topology;
        return topology.Queues.First(q => q.Name.EndsWith("_skipped"));
    }

    private static async Task<List<MessageEnvelope>> ConsumeFromQueueAsync(InMemoryQueue queue, int expectedCount)
    {
        using var cts = new CancellationTokenSource(Timeout);
        var items = new List<MessageEnvelope>();

        try
        {
            await foreach (var item in queue.ConsumeAsync(cts.Token))
            {
                items.Add(new MessageEnvelope(item.Envelope));
                item.Dispose();
                if (items.Count == expectedCount)
                {
                    cts.Cancel();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when we cancel after reading all messages.
        }

        return items;
    }

    private sealed class TestErrorEndpointConvention : IInMemoryReceiveEndpointConfigurationConvention
    {
        public void Configure(
            IMessagingConfigurationContext context,
            InMemoryMessagingTransport transport,
            InMemoryReceiveEndpointConfiguration configuration)
        {
            if (configuration is { Kind: ReceiveEndpointKind.Default, QueueName: { } queueName })
            {
                configuration.Features.GetOrSet<ReceiveFaultEndpointFeature>().Address ??=
                    new Uri($"{transport.Schema}:q/{queueName}_error");
            }
        }
    }

    private sealed class TestSkippedEndpointConvention : IInMemoryReceiveEndpointConfigurationConvention
    {
        public void Configure(
            IMessagingConfigurationContext context,
            InMemoryMessagingTransport transport,
            InMemoryReceiveEndpointConfiguration configuration)
        {
            if (configuration is { Kind: ReceiveEndpointKind.Default, QueueName: { } queueName })
            {
                configuration.Features.GetOrSet<ReceiveSkippedEndpointFeature>().Address ??=
                    new Uri($"{transport.Schema}:q/{queueName}_skipped");
            }
        }
    }

    private static (ReceiveDeadLetterMiddleware middleware, MockMessagingPools pools) CreateMiddleware(
        Func<IDispatchContext, ValueTask>? onExecute = null)
    {
        var transportOptions = new StubTransportOptions();
        var transport = new StubTransport();
        SetTransportOptions(transport, transportOptions);

        var endpoint = CreateDispatchEndpoint(transport, onExecute ?? (_ => ValueTask.CompletedTask));

        var dispatchContext = new DispatchContext();
        var pools = new MockMessagingPools(dispatchContext);
        var logger = NullLogger<ReceiveDeadLetterMiddleware>.Instance;

        var middleware = new ReceiveDeadLetterMiddleware(endpoint, pools, logger);
        return (middleware, pools);
    }

    private static StubDispatchEndpoint CreateDispatchEndpoint(
        MessagingTransport transport,
        Func<IDispatchContext, ValueTask> onExecute)
    {
        var endpoint = new StubDispatchEndpoint(transport);
        SetPipeline(endpoint, onExecute);
        return endpoint;
    }

    private static void SetPipeline(DispatchEndpoint endpoint, Func<IDispatchContext, ValueTask> handler)
    {
        var field = typeof(DispatchEndpoint).GetField("_pipeline", BindingFlags.NonPublic | BindingFlags.Instance)!;
        DispatchDelegate pipeline = ctx => handler(ctx);
        field.SetValue(endpoint, pipeline);
    }

    private static void SetTransportOptions(MessagingTransport transport, IReadOnlyTransportOptions options)
    {
        var prop = typeof(MessagingTransport).GetProperty(
            nameof(MessagingTransport.Options),
            BindingFlags.Public | BindingFlags.Instance)!;
        prop.SetValue(transport, options);
    }

    private sealed class StubTransportOptions : IReadOnlyTransportOptions
    {
        public MessageContentType? DefaultContentType => null;
        public MessagingRuntimeMode? RuntimeMode => null;
        public IReadOnlyTransportCircuitBreakerOptions CircuitBreaker => null!;
    }

    private sealed class StubMessagingOptions : IReadOnlyMessagingOptions
    {
        public MessageContentType DefaultContentType => new("application/json");
        public MessagingRuntimeMode RuntimeMode => MessagingRuntimeMode.DispatchAndReceive;
        public bool IsAotCompatible => false;
    }

    private sealed class StubHostInfo : IHostInfo
    {
        public string MachineName => "test-machine";
        public string ProcessName => "test-process";
        public int ProcessId => 1;
        public string? AssemblyName => "test";
        public string? AssemblyVersion => "1.0.0";
        public string? PackageVersion => "1.0.0";
        public string FrameworkVersion => ".NET 9.0";
        public string OperatingSystemVersion => "Linux";
        public string EnvironmentName => "Test";
        public string? ServiceName => "test-service";
        public string? ServiceVersion => "1.0.0";
        public Guid InstanceId => Guid.Empty;
        public IRuntimeInfo RuntimeInfo => null!;
    }

    private sealed class StubMessagingRuntime : IMessagingRuntime
    {
        public IHostInfo Host { get; } = new StubHostInfo();
        public IReadOnlyMessagingOptions Options { get; } = new StubMessagingOptions();
        public IServiceProvider Services => null!;
        public IBusNamingConventions Naming => null!;
        public IMessageTypeRegistry Messages => null!;
        public IMessageRouter Router => null!;
        public IEndpointRouter Endpoints => null!;
        public IConventionRegistry Conventions => null!;
        public ImmutableHashSet<Consumer> Consumers => [];
        public ImmutableArray<MessagingTransport> Transports => [];
        public IFeatureCollection Features => null!;
        public MessageBusDescription Description => null!;

        public IChangeToken GetChangeToken() => new CancellationChangeToken(CancellationToken.None);

        public DispatchEndpoint GetSendEndpoint(MessageType messageType) => null!;

        public DispatchEndpoint GetPublishEndpoint(MessageType messageType) => null!;

        public DispatchEndpoint GetDispatchEndpoint(Uri address) => null!;

        public MessageType GetMessageType(Type type) => null!;

        public MessageType? GetMessageType(string? identity) => null;

        public MessagingTransport? GetTransport(Uri address) => null;

        public ValueTask<RuntimeConsumer> AddConsumerAsync(
            Consumer consumer,
            Action<ReceiveEndpointConfiguration>? configure,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public ValueTask ClearMessagesAsync(CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class StubTransport : MessagingTransport
    {
        public override MessagingTopology Topology => null!;

        public override bool TryGetDispatchEndpoint(Uri address, [NotNullWhen(true)] out DispatchEndpoint? endpoint)
        {
            endpoint = null;
            return false;
        }

        public override DispatchEndpointConfiguration? CreateEndpointConfiguration(
            IMessagingConfigurationContext context,
            OutboundRoute route)
            => null;

        public override DispatchEndpointConfiguration? CreateEndpointConfiguration(
            IMessagingConfigurationContext context,
            Uri address)
            => null;

        public override ReceiveEndpointConfiguration? CreateEndpointConfiguration(
            IMessagingConfigurationContext context,
            InboundRoute route)
            => null;

        protected override MessagingTransportConfiguration CreateConfiguration(IMessagingSetupContext context) => null!;

        protected override ReceiveEndpoint CreateReceiveEndpoint() => null!;

        protected override DispatchEndpoint CreateDispatchEndpoint() => null!;
    }

    private sealed class StubReceiveEndpoint(MessagingTransport transport) : ReceiveEndpoint(transport)
    {
        protected override void OnInitialize(
            IMessagingConfigurationContext context,
            ReceiveEndpointConfiguration configuration)
        {
        }

        protected override void OnComplete(
            IMessagingConfigurationContext context,
            ReceiveEndpointConfiguration configuration)
        {
        }

        protected override ValueTask OnStartAsync(
            IMessagingRuntimeContext context,
            CancellationToken cancellationToken)
            => ValueTask.CompletedTask;

        protected override ValueTask OnStopAsync(
            IMessagingRuntimeContext context,
            CancellationToken cancellationToken)
            => ValueTask.CompletedTask;
    }

    private sealed class StubDispatchEndpoint : DispatchEndpoint
    {
        public StubDispatchEndpoint(MessagingTransport transport) : base(transport) { }

        protected override void OnInitialize(
            IMessagingConfigurationContext context,
            DispatchEndpointConfiguration configuration)
        { }

        protected override void OnComplete(
            IMessagingConfigurationContext context,
            DispatchEndpointConfiguration configuration)
        { }

        protected override ValueTask DispatchAsync(IDispatchContext context) => ValueTask.CompletedTask;
    }

    private sealed class MockMessagingPools : IMessagingPools
    {
        public int GetCount;
        public int ReturnCount;

        public ObjectPool<DispatchContext> DispatchContext { get; }
        public ObjectPool<ReceiveContext> ReceiveContext => null!;

        public MockMessagingPools(DispatchContext instance)
        {
            DispatchContext = new SimpleObjectPool<DispatchContext>(instance, this);
        }
    }

    private sealed class SimpleObjectPool<T>(T instance, MockMessagingPools tracker) : ObjectPool<T> where T : class
    {
        public override T Get()
        {
            Interlocked.Increment(ref tracker.GetCount);
            return instance;
        }

        public override void Return(T obj)
        {
            Interlocked.Increment(ref tracker.ReturnCount);
        }
    }

    /// <summary>
    /// Records in order the unmatched report, the acknowledgement and the end of the receive scope.
    /// </summary>
    private sealed class ReceiveTrace : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly ConcurrentQueue<string> _entries = new();
        private readonly ConcurrentQueue<MessageDeliveryEvent> _unmatched = new();
        private readonly TaskCompletionSource _acknowledged =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string[] Entries => [.. _entries];

        public MessageDeliveryEvent[] Unmatched => [.. _unmatched];

        public Task Acknowledged => _acknowledged.Task;

        public override IDisposable Receive(IReceiveContext context) => new ReceiveScope(_entries);

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.NoConsumerMatched)
            {
                _unmatched.Enqueue(delivery);
                _entries.Enqueue(nameof(MessageDeliveryKind.NoConsumerMatched));
            }
            else if (delivery.Kind == MessageDeliveryKind.Acknowledged)
            {
                _entries.Enqueue(nameof(MessageDeliveryKind.Acknowledged));
                _acknowledged.TrySetResult();
            }
        }

        private sealed class ReceiveScope(ConcurrentQueue<string> entries) : IDisposable
        {
            public void Dispose() => entries.Enqueue("ReceiveEnded");
        }
    }

    public sealed class DeadLetterTestEvent
    {
        public required string Id { get; init; }
    }

    /// <summary>
    /// Distinct event with no registered handler; used to exercise the no-consumer-matched path.
    /// </summary>
    public sealed class UnmatchedDeadLetterEvent
    {
        public required string Id { get; init; }
    }

    public sealed class DeadLetterTestEventHandler(MessageRecorder recorder) : IEventHandler<DeadLetterTestEvent>
    {
        public ValueTask HandleAsync(DeadLetterTestEvent message, CancellationToken cancellationToken)
        {
            recorder.Record(message);
            return default;
        }
    }

    public sealed class DeadLetterThrowingEventHandler : IEventHandler<DeadLetterTestEvent>
    {
        public ValueTask HandleAsync(DeadLetterTestEvent message, CancellationToken cancellationToken)
        {
            throw new InvalidOperationException($"Simulated failure for {message.Id}");
        }
    }

    public sealed class DeadLetterConditionalThrowHandler(MessageRecorder recorder) : IEventHandler<DeadLetterTestEvent>
    {
        public ConcurrentBag<string> ThrowForIds { get; } = [];

        public ValueTask HandleAsync(DeadLetterTestEvent message, CancellationToken cancellationToken)
        {
            if (ThrowForIds.Contains(message.Id))
            {
                throw new InvalidOperationException($"Configured to throw for {message.Id}");
            }

            recorder.Record(message);
            return default;
        }
    }
}
