using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Events;
using Mocha.Features;
using Mocha.Middlewares;
using Mocha.Transport.InMemory.Tests.Helpers;

namespace Mocha.Transport.InMemory.Tests.Behaviors;

public sealed class RuntimeConsumerTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AddConsumerAsync_Should_AnswerRequest_When_RequestTypeHasNoHandler()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var consumer = new TestConsumer(
            InboundRouteKind.Request,
            typeof(GetQuote),
            async context => await context.TryReplyAsync(new Quote(42)));
        await using var added = await host.AddAsync(consumer);

        // act
        var quote = await host.RequestQuoteAsync(TestToken);

        // assert
        Assert.Equal(new Quote(42), quote);
    }

    [Fact]
    public async Task AddConsumerAsync_Should_DeliverOneCopyToEach_When_HostHandlesTheEventToo()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var spy = new Inbox();
        await using var added = await host.AddAsync(Subscriber<OrderPlaced>("Spy", spy));

        // act
        await host.PublishAsync(new OrderPlaced("1"));
        await host.Deliveries.WaitAsync(MessageDeliveryKind.Acknowledged, 2, TestToken);

        // assert
        Assert.Equal(2, host.Deliveries.Of(MessageDeliveryKind.Enqueued).Count);
        Assert.Equal(["1"], spy.Received);
        Assert.Equal(["1"], host.Inbox.Received);
    }

    [Fact]
    public async Task AddConsumerAsync_Should_FaultTheRequest_When_ConsumerThrows()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var consumer = new TestConsumer(
            InboundRouteKind.Request,
            typeof(GetQuote),
            _ => throw new InvalidOperationException("no quote"));
        await using var added = await host.AddAsync(consumer);

        // act
        var exception = await Record.ExceptionAsync(() => host.RequestQuoteAsync(TestToken));

        // assert
        Assert.IsType<RemoteErrorException>(exception);
    }

    [Fact]
    public async Task AddConsumerAsync_Should_CompleteTheRequest_When_ConsumerAcknowledges()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        // The caller can continue before the consumer has the result of the acknowledgement.
        var acknowledged =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var consumer = new TestConsumer(
            InboundRouteKind.Send,
            typeof(ShipOrder),
            async context => acknowledged.SetResult(await context.TryAcknowledgeAsync()));
        await using var added = await host.AddAsync(consumer);

        // act
        await host.RequestShippingAsync(TestToken);

        // assert
        Assert.True(await acknowledged.Task.WaitAsync(s_timeout, TestToken));
    }

    [Fact]
    public async Task AddConsumerAsync_Should_LeaveTheCallerWaiting_When_ConsumerDoesNotAnswer()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var consumer = new TestConsumer(
            InboundRouteKind.Request,
            typeof(GetQuote),
            _ => ValueTask.CompletedTask);
        await using var added = await host.AddAsync(consumer);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestToken);

        // act
        var request = host.RequestQuoteAsync(caller.Token);
        await host.Deliveries.WaitAsync(MessageDeliveryKind.Acknowledged, 1, TestToken);
        var isWaiting = !request.IsCompleted;
        await caller.CancelAsync();

        // assert
        Assert.True(isWaiting);
        Assert.Single(host.Deliveries.Of(MessageDeliveryKind.Enqueued));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
    }

    [Fact]
    public async Task TryReplyAsync_Should_ReturnFalse_When_MessageHasNoResponseAddress()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var results = Channel.CreateUnbounded<(bool Replied, bool Acknowledged)>();
        var consumer = new TestConsumer(
            InboundRouteKind.Subscribe,
            typeof(OrderPlaced),
            async context => results.Writer.TryWrite(
                (await context.TryReplyAsync(new Quote(1)), await context.TryAcknowledgeAsync())));
        await using var added = await host.AddAsync(consumer);

        // act
        await host.PublishAsync(new OrderPlaced("1"));
        var result = await results.Reader.ReadAsync(TestToken)
            .AsTask()
            .WaitAsync(s_timeout, TestToken);

        // assert
        Assert.Equal((false, false), result);
    }

    [Fact]
    public async Task DisposeAsync_Should_RemoveRoutesEndpointAndBindings_When_SubscriberIsAdded()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var before = host.Snapshot();
        var added = await host.AddAsync(Subscriber<OrderPlaced>("Spy", new Inbox()));
        var during = host.Snapshot();

        // act
        await added.DisposeAsync();

        // assert
        Assert.NotEqual(before, during);
        Assert.Equal(before, host.Snapshot());
    }

    [Fact]
    public async Task DisposeAsync_Should_LeaveTheDescription_When_ConsumerWasRemovedBefore()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var first = await host.AddAsync(Subscriber<OrderPlaced>("Spy", new Inbox()));
        await first.DisposeAsync();
        var before = JsonSerializer.Serialize(host.Runtime.Description);
        var second = await host.AddAsync(Subscriber<OrderPlaced>("Spy", new Inbox()));

        // act
        await second.DisposeAsync();

        // assert
        Assert.Equal(before, JsonSerializer.Serialize(host.Runtime.Description));
    }

    [Fact]
    public async Task DisposeAsync_Should_RenewTheDescription_When_ConsumerWasAdded()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var before = host.DescribedEndpoints();
        var added = await host.AddAsync(Subscriber<OrderPlaced>("Spy", new Inbox()));
        var during = host.DescribedEndpoints();

        // act
        await added.DisposeAsync();

        // assert
        Assert.NotEqual(before, during);
        Assert.Equal(before, host.DescribedEndpoints());
    }

    [Fact]
    public async Task DisposeAsync_Should_RemoveErrorEndpoints_When_ConfigureSetsTheirAddresses()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var before = host.Snapshot();
        var added = await host.AddAsync(
            Subscriber<OrderPlaced>("Spy", new Inbox()),
            ForwardFailures);
        var during = host.DispatchEndpointNames();

        // act
        await added.DisposeAsync();

        // assert
        Assert.Contains("q/spy_error", during);
        Assert.Contains("q/spy_skipped", during);
        Assert.Equal(before, host.Snapshot());
    }

    [Fact]
    public async Task DisposeAsync_Should_KeepTheErrorEndpoint_When_AnotherAddedConsumerUsesIt()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var before = host.Snapshot();
        var first = await host.AddAsync(
            Subscriber<OrderPlaced>("First", new Inbox()),
            ForwardFailures);
        var second = await host.AddAsync(
            Subscriber<OrderPlaced>("Second", new Inbox()),
            ForwardFailures);

        // act
        await first.DisposeAsync();
        var kept = host.DispatchEndpointNames();
        await second.DisposeAsync();

        // assert
        Assert.Contains("q/spy_error", kept);
        Assert.Equal(before, host.Snapshot());
    }

    [Fact]
    public async Task DisposeAsync_Should_KeepTheErrorEndpoint_When_ItExistedBeforeTheAdd()
    {
        // arrange
        // The host sends to the error queue itself, so its dispatch endpoint exists already.
        await using var host = await TestHost.StartAsync(
            bus => bus.AddMessage<ShipOrder>(
                message => message.Send(route => route.ToInMemoryQueue("spy_error"))));
        var existing = host.DispatchEndpointNames();
        var before = host.Snapshot();
        var added = await host.AddAsync(
            Subscriber<OrderPlaced>("Spy", new Inbox()),
            ForwardFailures);

        // act
        await added.DisposeAsync();

        // assert
        Assert.Contains("q/spy_error", existing);
        Assert.Equal(before, host.Snapshot());
    }

    [Fact]
    public async Task AddConsumerAsync_Should_RemoveErrorEndpoints_When_ItFailsAfterCompletion()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var before = host.Snapshot();
        var stop = Task.CompletedTask;

        // act
        var exception = await Record.ExceptionAsync(
            async () => await host.AddAsync(
                Receiver("Receiver", new Inbox()),
                configuration =>
                {
                    ForwardFailures(configuration);
                    // No bindings: whether an add records them depends on how far the stop is.
                    configuration.BindMode = MessagingBindMode.Explicit;
                    stop = host.Runtime.StopAsync(TestToken).AsTask();
                }));
        await stop;

        // assert
        Assert.IsType<InvalidOperationException>(exception);
        Assert.Equal(before, host.Snapshot());
    }

    [Fact]
    public async Task AddConsumerAsync_Should_ReadTheQueue_When_DispatchEndpointSendsToIt()
    {
        // arrange
        await using var host = await TestHost.StartAsync(
            configureTransport: transport => transport
                .DispatchEndpoint("shipping")
                .ToQueue("warehouse")
                .Send<ShipOrder>());
        var spy = new Inbox();
        await using var added = await host.AddAsync(Receiver("Receiver", spy));

        // act
        await host.SendAsync(new ShipOrder("1"));
        await spy.WaitAsync();

        // assert
        var endpoint = Assert.IsType<InMemoryReceiveEndpoint>(added.Endpoint);
        Assert.Equal("warehouse", endpoint.Queue.Name);
        Assert.Equal(["1"], spy.Received);
    }

    [Fact]
    public async Task AddConsumerAsync_Should_Throw_When_HostEndpointReadsTheQueue()
    {
        // arrange
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await TestHost.StartAsync(
            bus =>
            {
                bus.Services.AddSingleton(release);
                bus.AddRequestHandler<ShipOrderHandler>();
                bus.AddMessage<ShipOrder>(
                    message => message.Send(route => route.ToInMemoryQueue("warehouse")));
            },
            transport => transport
                .Endpoint("warehouse")
                .Handler<ShipOrderHandler>()
                .MaxConcurrency(1));
        await host.SendAsync(new ShipOrder("1"));
        await host.SendAsync(new ShipOrder("2"));
        var before = host.Snapshot();

        // act
        var exception = await Record.ExceptionAsync(
            async () => await host.AddAsync(Receiver("Receiver", new Inbox())));
        release.SetResult();
        string[] received = [await host.Inbox.WaitAsync(), await host.Inbox.WaitAsync()];

        // assert
        Assert.IsType<InvalidOperationException>(exception);
        Assert.Equal(
            "The queue 'warehouse' is already read by the receive endpoint 'warehouse' on the "
            + "transport 'memory'.",
            exception.Message);
        Assert.Equal(before, host.Snapshot());
        Assert.Equal(["1", "2"], received);
    }

    [Fact]
    public async Task DisposeAsync_Should_LeaveOnlyTheHostHandler_When_EventIsPublished()

    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var spy = new Inbox();
        var added = await host.AddAsync(Subscriber<OrderPlaced>("Spy", spy));
        await added.DisposeAsync();

        // act
        await host.PublishAsync(new OrderPlaced("1"));
        await host.Deliveries.WaitAsync(MessageDeliveryKind.Acknowledged, 1, TestToken);

        // assert
        Assert.Single(host.Deliveries.Of(MessageDeliveryKind.Enqueued));
        Assert.Equal(["1"], host.Inbox.Received);
        Assert.Empty(spy.Received);
    }

    [Fact]
    public async Task DisposeAsync_Should_KeepTheEventFlowing_When_AnotherAddedSubscriberRemains()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var before = host.Links();
        var first = await host.AddAsync(Subscriber<OrderShipped>("First", new Inbox()));
        var spy = new Inbox();
        var second = await host.AddAsync(Subscriber<OrderShipped>("Second", spy));
        await first.DisposeAsync();

        // act
        await host.PublishAsync(new OrderShipped("1"));
        await spy.WaitAsync();
        await second.DisposeAsync();

        // assert
        Assert.Equal(["1"], spy.Received);
        Assert.Equal(before, host.Links());
    }

    [Fact]
    public async Task AddConsumerAsync_Should_Deliver_When_SameMessageTypeWasAddedAndRemovedBefore()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var first = new Inbox();
        var removed = await host.AddAsync(Receiver("Receiver", first));
        await removed.DisposeAsync();
        var second = new Inbox();
        await using var added = await host.AddAsync(Receiver("Receiver", second));

        // act
        await host.SendAsync(new ShipOrder("1"));
        await second.WaitAsync();

        // assert
        Assert.Empty(first.Received);
        Assert.Equal(["1"], second.Received);
    }

    [Fact]
    public async Task DisposeAsync_Should_DoNothing_When_CalledTwice()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var consumer = Receiver("Receiver", new Inbox());
        var added = await host.AddAsync(consumer);
        await added.DisposeAsync();

        // act
        await added.DisposeAsync();

        // assert
        Assert.Equal(1, consumer.Disposals);
    }

    [Fact]
    public async Task Remove_Should_DoNothing_When_RouteOrEndpointIsUnknown()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var consumer = Receiver("Receiver", new Inbox());
        var added = await host.AddAsync(consumer);
        var route = Assert.Single(host.Runtime.Router.GetInboundByConsumer(consumer));
        await added.DisposeAsync();
        var before = host.Snapshot();
        var changed = added.Endpoint.Transport.GetChangeToken();

        // act
        host.Runtime.Router.Remove(route);
        added.Endpoint.Transport.RemoveEndpoint(added.Endpoint);

        // assert
        Assert.False(changed.HasChanged);
        Assert.Equal(before, host.Snapshot());
    }

    [Fact]
    public async Task DisposeAsync_Should_DropQueuedMessagesBeforeItStops_When_HandlerIsBusy()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var handler = new BlockingHandler();
        var added = await host.AddAsync(
            new TestConsumer(InboundRouteKind.Send, typeof(ShipOrder), handler.HandleAsync),
            endpoint => endpoint.MaxConcurrency = 1);
        await host.SendAsync(new ShipOrder("running"));
        await handler.WaitUntilEnteredAsync();
        await host.SendAsync(new ShipOrder("queued"));

        // act
        await added.DisposeAsync();
        var kinds = host.Deliveries
            .Of(MessageDeliveryKind.SettlementSkipped, MessageDeliveryKind.ReceiverStopped)
            .Select(fact => fact.Kind)
            .ToArray();
        handler.Release();

        // assert
        Assert.Equal(
            [MessageDeliveryKind.SettlementSkipped, MessageDeliveryKind.ReceiverStopped],
            kinds);
    }

    [Fact]
    public async Task DisposeAsync_Should_TakeNoLaterMessage_When_OldHandlerIsStillBlocked()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var old = new BlockingHandler();
        var removed = await host.AddAsync(
            new TestConsumer(InboundRouteKind.Send, typeof(ShipOrder), old.HandleAsync),
            endpoint => endpoint.MaxConcurrency = 1);
        await host.SendAsync(new ShipOrder("first"));
        await old.WaitUntilEnteredAsync();
        await removed.DisposeAsync();

        var spy = new Inbox();
        var busy = new BlockingHandler();
        await using var added = await host.AddAsync(
            new TestConsumer(
                InboundRouteKind.Send,
                typeof(ShipOrder),
                async context =>
                {
                    var id = context.GetMessage<ShipOrder>()!.Id;
                    spy.Add(id);

                    if (id == "second")
                    {
                        await busy.HandleAsync(context);
                    }
                }),
            endpoint => endpoint.MaxConcurrency = 1);

        // act
        await host.SendAsync(new ShipOrder("second"));
        await busy.WaitUntilEnteredAsync();
        await host.SendAsync(new ShipOrder("third"));
        old.Release();
        await host.Deliveries.WaitAsync(MessageDeliveryKind.Acknowledged, 1, TestToken);
        busy.Release();
        await spy.WaitAsync();
        await spy.WaitAsync();

        // assert
        Assert.Equal(["second", "third"], spy.Received);
    }

    [Fact]
    public async Task ConsumeAsync_Should_TakeNoFurtherItem_When_ReaderIsCancelled()
    {
        // arrange
        await using var host = await TestHost.StartAsync(
            configureTransport: transport => transport.DeclareQueue("audit"));
        var queue = host.Topology.Queues.Single(q => q.Name == "audit");
        await queue.SendAsync(new MessageEnvelope { MessageId = "1" }, TestToken);
        await queue.SendAsync(new MessageEnvelope { MessageId = "2" }, TestToken);
        using var reading = new CancellationTokenSource();
        await using var items = queue.ConsumeAsync(reading.Token).GetAsyncEnumerator(TestToken);
        Assert.True(await items.MoveNextAsync());
        items.Current.Dispose();

        // act
        await reading.CancelAsync();
        var exception = await Record.ExceptionAsync(async () => await items.MoveNextAsync());

        // assert
        Assert.IsType<OperationCanceledException>(exception, exactMatch: false);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_HoldBackAddAndRemove_When_ItWaitsForAHandler()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var handler = new BlockingHandler();
        var removed = await host.AddAsync(
            new TestConsumer(InboundRouteKind.Send, typeof(ShipOrder), handler.HandleAsync));
        await host.SendAsync(new ShipOrder("1"));
        await handler.WaitUntilEnteredAsync();

        // act
        var clear = host.ClearAsync();
        var add = host.AddAsync(Subscriber<OrderPlaced>("Spy", new Inbox())).AsTask();
        var remove = removed.DisposeAsync().AsTask();
        var isHeldBack = !add.IsCompleted && !remove.IsCompleted;
        handler.Release();
        await Task.WhenAll(clear, add, remove).WaitAsync(s_timeout, TestToken);

        // assert
        Assert.True(isHeldBack);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_CancelTheHandler_When_ConsumerWasAdded()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var handler = new BlockingHandler();
        await using var added = await host.AddAsync(
            new TestConsumer(
                InboundRouteKind.Send,
                typeof(ShipOrder),
                context => handler.HandleAsync(context, context.CancellationToken)));
        await host.SendAsync(new ShipOrder("1"));
        await handler.WaitUntilEnteredAsync();

        // act
        await host.ClearAsync();

        // assert
        Assert.True(handler.IsCancelled);
    }

    [Fact]
    public async Task AddConsumerAsync_Should_UndoEveryStep_When_PipelineCannotBeBuilt()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var before = host.Snapshot();
        var consumer = Subscriber<OrderPlaced>("Spy", new Inbox());

        // act
        var exception = await Record.ExceptionAsync(
            async () => await host.AddAsync(
                consumer,
                configuration =>
                {
                    ForwardFailures(configuration);
                    configuration.ReceivePipelineModifiers.Add(
                        _ => throw new NotImplementedException());
                }));

        // assert
        Assert.IsType<NotImplementedException>(exception);
        Assert.Equal(before, host.Snapshot());
        Assert.Equal(1, consumer.Disposals);
        Assert.Empty(host.Runtime.Router.GetInboundByConsumer(consumer));
    }

    [Fact]
    public async Task AddConsumerAsync_Should_Throw_When_EndpointOfTheSameNameExists()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var spy = new Inbox();
        await using var added = await host.AddAsync(Receiver("First", spy));
        var before = host.Snapshot();
        var duplicate = Receiver("Second", new Inbox());

        // act
        var exception = await Record.ExceptionAsync(
            async () => await host.AddAsync(duplicate));

        // assert
        Assert.IsType<InvalidOperationException>(exception);
        Assert.Equal(
            "The transport 'memory' already has a receive endpoint with the name "
                + $"'{added.Endpoint.Name}'.",
            exception.Message);
        Assert.Equal(before, host.Snapshot());
    }

    [Fact]
    public async Task AddConsumerAsync_Should_Throw_When_ConsumerWasAddedBefore()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var consumer = Receiver("Receiver", new Inbox());
        await using var added = await host.AddAsync(consumer);
        var before = host.Snapshot();

        // act
        var exception = await Record.ExceptionAsync(async () => await host.AddAsync(consumer));

        // assert
        Assert.IsType<InvalidOperationException>(exception);
        Assert.Equal(before, host.Snapshot());
        Assert.Equal(0, consumer.Disposals);
    }

    [Fact]
    public async Task AddConsumerAsync_Should_Throw_When_RoutesAreOfDifferentKinds()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var consumer = new TestConsumer(
            "Mixed",
            [
                (InboundRouteKind.Subscribe, typeof(OrderPlaced)),
                (InboundRouteKind.Send, typeof(ShipOrder))
            ],
            _ => ValueTask.CompletedTask);

        // act
        var exception = await Record.ExceptionAsync(async () => await host.AddAsync(consumer));

        // assert
        Assert.IsType<InvalidOperationException>(exception);
        Assert.Equal(
            "The routes of the consumer 'Mixed' must all be of one kind: subscribe, send or "
                + "request.",
            exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddConsumerAsync_Should_Throw_When_RuntimeIsNotRunning(bool wasStarted)
    {
        // arrange
        var runtime = InMemoryBusFixture.CreateRuntime(_ => { });

        if (wasStarted)
        {
            await runtime.StartAsync(TestToken);
            await runtime.StopAsync(TestToken);
        }

        // act
        var exception = await Record.ExceptionAsync(
            async () => await runtime.AddConsumerAsync(
                Receiver("Receiver", new Inbox()),
                configure: null,
                TestToken));

        // assert
        Assert.IsType<InvalidOperationException>(exception);
        Assert.Equal(
            "A consumer cannot be added because the bus is not running.",
            exception.Message);
    }

    [Fact]
    public async Task AddConsumerAsync_Should_ReadTheQueue_When_SendRouteNamesOne()
    {
        // arrange
        await using var host = await TestHost.StartAsync(
            bus => bus.AddMessage<ShipOrder>(
                message => message.Send(route => route.ToInMemoryQueue("warehouse"))));
        var spy = new Inbox();
        await using var added = await host.AddAsync(Receiver("Receiver", spy));

        // act
        await host.SendAsync(new ShipOrder("1"));
        await spy.WaitAsync();

        // assert
        var endpoint = Assert.IsType<InMemoryReceiveEndpoint>(added.Endpoint);
        Assert.Equal("warehouse", endpoint.Queue.Name);
        Assert.Equal(["1"], spy.Received);
    }

    [Fact]
    public async Task AddConsumerAsync_Should_UseThePublishingTransport_When_TwoAreRegistered()
    {
        // arrange
        await using var host = await TestHost.StartAsync(
            bus => bus
                .AddMessage<OrderShipped>(
                    message => message.Publish(
                        route => route.ToInMemoryTopic("other", "shipped")))
                .AddInMemory(transport => transport.Name("other").Schema("other")),
            transport => transport.IsDefaultTransport());
        var spy = new Inbox();
        await using var added = await host.AddAsync(Subscriber<OrderShipped>("Spy", spy));

        // act
        await host.PublishAsync(new OrderShipped("1"));
        await spy.WaitAsync();

        // assert
        Assert.Equal("other", added.Endpoint.Transport.Name);
        Assert.Equal(["1"], spy.Received);
    }

    [Fact]
    public async Task AddConsumerAsync_Should_UseTheEndpointPolicy_When_ConfigureSetsOne()
    {
        // arrange
        await using var host = await TestHost.StartAsync(
            bus => bus.AddResilience(
                policy => policy
                    .On<InvalidOperationException>()
                    .Retry(3, TimeSpan.FromMilliseconds(1), RetryBackoffType.Constant)));
        var calls = 0;
        await using var added = await host.AddAsync(
            new TestConsumer(
                InboundRouteKind.Request,
                typeof(GetQuote),
                _ =>
                {
                    Interlocked.Increment(ref calls);
                    throw new InvalidOperationException("no quote");
                }),
            endpoint => endpoint.Features
                .GetOrSet<ExceptionPolicyFeature>()
                .Configure(
                    policy => policy
                        .On<InvalidOperationException>()
                        .Retry(1, TimeSpan.FromMilliseconds(1), RetryBackoffType.Constant)));

        // act
        var exception = await Record.ExceptionAsync(() => host.RequestQuoteAsync(TestToken));

        // assert
        Assert.IsType<RemoteErrorException>(exception);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task AddConsumerAsync_Should_BindTheQueue_When_TransportBindsExplicitly()
    {
        // arrange
        await using var host = await TestHost.StartAsync(
            configureTransport: transport =>
            {
                transport.BindExplicitly();
                transport.Endpoint("orders").Handler<OrderPlacedHandler>();
            });
        var spy = new Inbox();
        (bool? AutoProvision, MessagingBindMode? BindMode) configured = default;
        await using var added = await host.AddAsync(
            Subscriber<OrderShipped>("Spy", spy),
            endpoint => configured = (endpoint.AutoProvision, endpoint.BindMode));

        // act
        await host.PublishAsync(new OrderShipped("1"));
        await spy.WaitAsync();

        // assert
        Assert.Equal((true, MessagingBindMode.Implicit), configured);
        Assert.Equal(["1"], spy.Received);
    }

    [Fact]
    public async Task AddConsumerAsync_Should_Throw_When_RoutesNeedTwoEndpoints()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var before = host.Snapshot();
        var consumer = new TestConsumer(
            "Wide",
            [
                (InboundRouteKind.Send, typeof(ShipOrder)),
                (InboundRouteKind.Send, typeof(OrderShipped))
            ],
            _ => ValueTask.CompletedTask);

        // act
        var exception = await Record.ExceptionAsync(async () => await host.AddAsync(consumer));

        // assert
        Assert.IsType<InvalidOperationException>(exception);
        Assert.Equal(
            "The routes of the consumer 'Wide' need more than one receive endpoint.",
            exception.Message);
        Assert.Equal(before, host.Snapshot());
    }

    [Fact]
    public async Task AddConsumerAsync_Should_Throw_When_RoutesGoToDifferentQueues()
    {
        // arrange
        await using var host = await TestHost.StartAsync(
            bus =>
            {
                bus.AddMessage<OrderPlaced>(
                    message => message.Publish(route => route.ToInMemoryQueue("placed")));
                bus.AddMessage<OrderShipped>(
                    message => message.Publish(route => route.ToInMemoryQueue("shipped")));
            });
        var before = host.Snapshot();
        var consumer = new TestConsumer(
            "Spy",
            [
                (InboundRouteKind.Subscribe, typeof(OrderPlaced)),
                (InboundRouteKind.Subscribe, typeof(OrderShipped))
            ],
            _ => ValueTask.CompletedTask);

        // act
        var exception = await Record.ExceptionAsync(async () => await host.AddAsync(consumer));

        // assert
        Assert.IsType<InvalidOperationException>(exception);
        Assert.Equal(
            "The routes of the consumer 'Spy' need more than one receive endpoint.",
            exception.Message);
        Assert.Equal(before, host.Snapshot());
    }

    [Fact]
    public async Task StopAsync_Should_StopTheEndpoint_When_ConsumerWasAdded()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        await using var added = await host.AddAsync(Receiver("Receiver", new Inbox()));

        // act
        await host.Runtime.StopAsync(TestToken);

        // assert
        Assert.False(added.Endpoint.IsStarted);
    }

    [Fact]
    public async Task AddConsumerAsync_Should_Throw_When_RuntimeStopsDuringTheAdd()
    {
        // arrange
        await using var host = await TestHost.StartAsync();
        var consumer = Receiver("Receiver", new Inbox());
        var stop = Task.CompletedTask;

        // act
        var exception = await Record.ExceptionAsync(
            async () => await host.AddAsync(
                consumer,
                _ => stop = host.Runtime.StopAsync(TestToken).AsTask()));
        await stop;

        // assert
        Assert.IsType<InvalidOperationException>(exception);
        Assert.Equal(1, consumer.Disposals);
        Assert.Empty(host.Runtime.Router.GetInboundByConsumer(consumer));
    }

    [Fact]
    public async Task ProvisionEndpointAsync_Should_Throw_When_TransportDoesNotOverrideIt()
    {
        // arrange
        var transport = new FixedTopologyTransport { Name = "fixed" };

        // act
        var exception = await Record.ExceptionAsync(
            async () => await transport.ProvisionAsync(null!, TestToken));

        // assert
        Assert.IsType<NotSupportedException>(exception);
        Assert.Equal(
            "The transport 'fixed' cannot add a receive endpoint to a running bus.",
            exception.Message);
    }

    private static void ForwardFailures(ReceiveEndpointConfiguration configuration)
    {
        configuration.Features.GetOrSet<ReceiveFaultEndpointFeature>().Address =
            new Uri("memory:q/spy_error");
        configuration.Features.GetOrSet<ReceiveSkippedEndpointFeature>().Address =
            new Uri("memory:q/spy_skipped");
    }

    private static TestConsumer Subscriber<TEvent>(string name, Inbox inbox)
        where TEvent : IOrderMessage
        => new(
            name,
            [(InboundRouteKind.Subscribe, typeof(TEvent))],
            context =>
            {
                inbox.Add(context.GetMessage<TEvent>()!.Id);
                return ValueTask.CompletedTask;
            });

    private static TestConsumer Receiver(string name, Inbox inbox)
        => new(
            name,
            [(InboundRouteKind.Send, typeof(ShipOrder))],
            context =>
            {
                inbox.Add(context.GetMessage<ShipOrder>()!.Id);
                return ValueTask.CompletedTask;
            });

    public interface IOrderMessage
    {
        string Id { get; }
    }

    public sealed record OrderPlaced(string Id) : IOrderMessage;

    public sealed record OrderShipped(string Id) : IOrderMessage;

    public sealed record ShipOrder(string Id);

    public sealed record GetQuote : IEventRequest<Quote>;

    public sealed record Quote(int Price);

    public sealed class OrderPlacedHandler(Inbox inbox) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            inbox.Add(message.Id);
            return ValueTask.CompletedTask;
        }
    }

    public sealed class ShipOrderHandler(Inbox inbox, TaskCompletionSource release)
        : IEventRequestHandler<ShipOrder>
    {
        public async ValueTask HandleAsync(ShipOrder request, CancellationToken cancellationToken)
        {
            await release.Task.WaitAsync(cancellationToken);
            inbox.Add(request.Id);
        }
    }

    public sealed class Inbox

    {
        private readonly Channel<string> _added = Channel.CreateUnbounded<string>();
        private readonly List<string> _received = [];

        public IReadOnlyList<string> Received
        {
            get
            {
                lock (_received)
                {
                    return [.. _received];
                }
            }
        }

        public void Add(string id)
        {
            lock (_received)
            {
                _received.Add(id);
            }

            _added.Writer.TryWrite(id);
        }

        /// <summary>
        /// Waits for the next message that was not waited for yet.
        /// </summary>
        public Task<string> WaitAsync()
            => _added.Reader.ReadAsync(TestToken).AsTask().WaitAsync(s_timeout, TestToken);
    }

    private sealed class BlockingHandler
    {
        private readonly TaskCompletionSource _entered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource _released =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsCancelled { get; private set; }

        public ValueTask HandleAsync(IConsumeContext context)
            => HandleAsync(context, CancellationToken.None);

        public async ValueTask HandleAsync(
            IConsumeContext context,
            CancellationToken cancellationToken)
        {
            _entered.TrySetResult();

            try
            {
                await _released.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                IsCancelled = true;
                throw;
            }
        }

        public Task WaitUntilEnteredAsync() => _entered.Task.WaitAsync(s_timeout, TestToken);

        public void Release() => _released.TrySetResult();
    }

    private sealed class TestConsumer(
        string name,
        (InboundRouteKind Kind, Type MessageType)[] routes,
        Func<IConsumeContext, ValueTask> consume) : Consumer
    {
        public TestConsumer(
            InboundRouteKind kind,
            Type messageType,
            Func<IConsumeContext, ValueTask> consume)
            : this("Test", [(kind, messageType)], consume)
        {
        }

        public int Disposals { get; private set; }

        protected override void Configure(IConsumerDescriptor descriptor)
        {
            descriptor.Name(name);

            foreach (var (kind, messageType) in routes)
            {
                descriptor.AddRoute(route => route.MessageType(messageType).Kind(kind));
            }
        }

        protected override ValueTask ConsumeAsync(IConsumeContext context) => consume(context);

        public override ValueTask DisposeAsync()
        {
            Disposals++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FixedTopologyTransport : MessagingTransport
    {
        public override MessagingTopology Topology => throw new NotSupportedException();

        public override bool TryGetDispatchEndpoint(
            Uri address,
            [NotNullWhen(true)] out DispatchEndpoint? endpoint)
            => throw new NotSupportedException();

        protected override MessagingTransportConfiguration CreateConfiguration(
            IMessagingSetupContext context)
            => throw new NotSupportedException();

        protected override ReceiveEndpoint CreateReceiveEndpoint()
            => throw new NotSupportedException();

        protected override DispatchEndpoint CreateDispatchEndpoint()
            => throw new NotSupportedException();
    }

    private sealed class TestHost(
        ServiceProvider services,
        Inbox inbox,
        DeliveryRecorder deliveries) : IAsyncDisposable
    {
        public Inbox Inbox => inbox;

        public DeliveryRecorder Deliveries => deliveries;

        public MessagingRuntime Runtime
            => (MessagingRuntime)services.GetRequiredService<IMessagingRuntime>();

        public InMemoryMessagingTopology Topology
            => (InMemoryMessagingTopology)Transport.Topology;

        private MessagingTransport Transport
            => Runtime.Transports.Single(transport => transport.Name == "memory");

        public static async Task<TestHost> StartAsync(
            Action<IMessageBusHostBuilder>? configure = null,
            Action<IInMemoryMessagingTransportDescriptor>? configureTransport = null)
        {
            var inbox = new Inbox();
            var deliveries = new DeliveryRecorder();
            var collection = new ServiceCollection()
                .AddSingleton(inbox)
                .AddSingleton<IMessagingDiagnosticEventListener>(deliveries);
            var builder = collection.AddMessageBus().AddEventHandler<OrderPlacedHandler>();
            configure?.Invoke(builder);
            builder.AddInMemory(transport => configureTransport?.Invoke(transport));

            var services = collection.BuildServiceProvider();
            var host = new TestHost(services, inbox, deliveries);
            await host.Runtime.StartAsync(TestToken);
            return host;
        }

        public ValueTask<RuntimeConsumer> AddAsync(
            Consumer consumer,
            Action<ReceiveEndpointConfiguration>? configure = null)
            => Runtime.AddConsumerAsync(consumer, configure, TestToken);

        public Task ClearAsync()
            => Runtime.ClearMessagesAsync(TestToken).AsTask().WaitAsync(s_timeout, TestToken);

        public async Task PublishAsync<T>(T message) where T : notnull
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider
                .GetRequiredService<IMessageBus>()
                .PublishAsync(message, TestToken);
        }

        public async Task SendAsync<T>(T message) where T : notnull
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider
                .GetRequiredService<IMessageBus>()
                .SendAsync(message, TestToken);
        }

        public async Task<Quote> RequestQuoteAsync(CancellationToken cancellationToken)
        {
            await using var scope = services.CreateAsyncScope();
            return await scope.ServiceProvider
                .GetRequiredService<IMessageBus>()
                .RequestAsync(new GetQuote(), cancellationToken)
                .AsTask()
                .WaitAsync(s_timeout, TestToken);
        }

        public async Task RequestShippingAsync(CancellationToken cancellationToken)
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider
                .GetRequiredService<IMessageBus>()
                .RequestAsync(new ShipOrder("1"), cancellationToken)
                .AsTask()
                .WaitAsync(s_timeout, TestToken);
        }

        /// <summary>
        /// Returns the routes, endpoints and bindings that the bus has now.
        /// </summary>
        public string Snapshot()
        {
            // Not the description of the runtime, which is cached until an endpoint set changes.
            var transport = Transport.Describe();

            return JsonSerializer.Serialize(
                new
                {
                    Inbound = Runtime.Router.InboundRoutes.Select(route => route.Describe()),
                    Outbound = Runtime.Router.OutboundRoutes.Select(route => route.Describe()),
                    transport.ReceiveEndpoints,
                    transport.DispatchEndpoints,
                    transport.Topology!.Links,
                    Router = Runtime.Endpoints.Endpoints
                        .Select(endpoint => endpoint.Address.ToString())
                        .Order()
                });
        }

        public string DescribedEndpoints()
            => JsonSerializer.Serialize(
                Runtime.Description.Transports.Single(t => t.Name == Transport.Name)
                    .ReceiveEndpoints);

        public IReadOnlyList<string> DispatchEndpointNames()
            => [.. Transport.DispatchEndpoints.Select(endpoint => endpoint.Name)];

        public IReadOnlyList<string> Links()
            => [.. Topology.Bindings.Select(binding => binding.Address.ToString())];

        public ValueTask DisposeAsync() => services.DisposeAsync();
    }
}
