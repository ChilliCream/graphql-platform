using System.Reflection;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Events;
using Mocha.Features;
using Mocha.Transport.Postgres.Tests.Helpers;
using Npgsql;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public sealed class RuntimeConsumerTests(PostgresFixture fixture)
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AddConsumerAsync_Should_AnswerRequest_When_RequestTypeHasNoHandler()
    {
        // arrange
        await using var host = await StartAsync();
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
        await using var host = await StartAsync();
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
        await using var host = await StartAsync();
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
        await using var host = await StartAsync();
        // The caller can continue before the consumer has the result of the acknowledgement.
        var acknowledged =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var consumer = new TestConsumer(
            InboundRouteKind.Send,
            typeof(ShipOrder),
            async context => acknowledged.SetResult(await context.TryAcknowledgeAsync()));
        await using var added = await host.AddAsync(consumer);

        // act
        await host.RequestShippingAsync();

        // assert
        Assert.True(await acknowledged.Task.WaitAsync(s_timeout, TestToken));
    }

    [Fact]
    public async Task AddConsumerAsync_Should_LeaveTheCallerWaiting_When_ConsumerDoesNotAnswer()
    {
        // arrange
        await using var host = await StartAsync();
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
        await using var host = await StartAsync();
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
    public async Task DisposeAsync_Should_RemoveRoutesEndpointAndRows_When_SubscriberIsAdded()
    {
        // arrange
        await using var host = await StartAsync();
        var before = host.Snapshot();
        var rowsBefore = await host.ReadRowsAsync();
        var added = await host.AddAsync(Subscriber<OrderPlaced>("Spy", new Inbox()));
        var during = host.Snapshot();
        var rowsDuring = await host.ReadRowsAsync();

        // act
        await added.DisposeAsync();

        // assert
        Assert.NotEqual(before, during);
        Assert.Equal(before, host.Snapshot());
        Assert.NotEqual(rowsBefore, rowsDuring);
        Assert.Equal(rowsBefore, await host.ReadRowsAsync());
    }

    [Fact]
    public async Task DisposeAsync_Should_LeaveTheDescription_When_ConsumerWasRemovedBefore()
    {
        // arrange
        await using var host = await StartAsync();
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
        await using var host = await StartAsync();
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
        await using var host = await StartAsync();
        var before = host.Snapshot();
        var rowsBefore = await host.ReadRowsAsync();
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
        Assert.Equal(rowsBefore, await host.ReadRowsAsync());
    }

    [Fact]
    public async Task DisposeAsync_Should_KeepTheErrorQueue_When_AnotherAddedConsumerUsesIt()
    {
        // arrange
        await using var host = await StartAsync();
        var before = host.Snapshot();
        var rowsBefore = await host.ReadRowsAsync();
        var first = await host.AddAsync(
            Subscriber<OrderPlaced>("First", new Inbox()),
            ForwardFailures);
        var second = await host.AddAsync(
            Subscriber<OrderPlaced>("Second", new Inbox()),
            ForwardFailures);

        // act
        await first.DisposeAsync();
        var keptEndpoints = host.DispatchEndpointNames();
        var keptRows = await host.ReadNamesAsync();
        await second.DisposeAsync();

        // assert
        Assert.Contains("q/spy_error", keptEndpoints);
        Assert.Contains("queue spy_error", keptRows);
        Assert.Equal(before, host.Snapshot());
        Assert.Equal(rowsBefore, await host.ReadRowsAsync());
    }

    [Fact]
    public async Task DisposeAsync_Should_KeepTheErrorEndpoint_When_ItExistedBeforeTheAdd()
    {
        // arrange
        // The host sends to the error queue itself, so its dispatch endpoint exists already.
        await using var host = await StartAsync(
            bus => bus.AddMessage<ShipOrder>(
                message => message.Send(route => route.ToPostgresQueue("spy_error"))));
        var existing = host.DispatchEndpointNames();
        var before = host.Snapshot();
        var rowsBefore = await host.ReadRowsAsync();
        var added = await host.AddAsync(
            Subscriber<OrderPlaced>("Spy", new Inbox()),
            ForwardFailures);

        // act
        await added.DisposeAsync();

        // assert
        Assert.Contains("q/spy_error", existing);
        Assert.Equal(before, host.Snapshot());
        Assert.Equal(rowsBefore, await host.ReadRowsAsync());
    }

    [Fact]
    public async Task AddConsumerAsync_Should_UndoEveryStep_When_ItFailsAfterTheEndpointStarted()
    {
        // arrange
        await using var host = await StartAsync();
        var before = host.Snapshot();
        var rowsBefore = await host.ReadRowsAsync();
        var namesBefore = await host.ReadNamesAsync();
        var receivers = host.Deliveries.Of(MessageDeliveryKind.ReceiverStarted).Count;

        // act
        var exception = await Record.ExceptionAsync(
            async () => await host.AddAsync(
                Subscriber<OrderPlaced>("Spy", new Inbox()),
                // The token changes when the endpoint is started, which is the last step.
                _ => host.Transport.GetChangeToken()
                    .RegisterChangeCallback(_ => throw new InvalidOperationException(), null)));
        var rows = await host.ReadRowsAsync();
        await host.EvictAndRecoverAsync();

        // assert
        Assert.IsType<AggregateException>(exception);
        Assert.Equal(receivers + 1, host.Deliveries.Of(MessageDeliveryKind.ReceiverStarted).Count);
        Assert.Equal(before, host.Snapshot());
        Assert.Equal(rowsBefore, rows);
        Assert.Equal(namesBefore, await host.ReadNamesAsync());
    }

    [Fact]
    public async Task AddConsumerAsync_Should_LeaveNoRows_When_ProvisioningFails()
    {
        // arrange
        await using var host = await StartAsync();
        await host.ExecuteAsync(
            """
            CREATE FUNCTION refuse_row() RETURNS trigger LANGUAGE plpgsql
                AS $$ BEGIN RAISE EXCEPTION 'refused'; END $$;
            CREATE TRIGGER refuse_row BEFORE INSERT ON mocha_queue_subscription
                FOR EACH ROW EXECUTE FUNCTION refuse_row();
            """);
        var before = host.Snapshot();
        var rowsBefore = await host.ReadRowsAsync();

        // act
        var exception = await Record.ExceptionAsync(
            async () => await host.AddAsync(Subscriber<OrderPlaced>("Spy", new Inbox())));

        // assert
        Assert.IsType<PostgresException>(exception);
        Assert.Equal(before, host.Snapshot());
        Assert.Equal(rowsBefore, await host.ReadRowsAsync());
    }

    [Fact]
    public async Task AddConsumerAsync_Should_UndoEveryStep_When_PipelineCannotBeBuilt()
    {
        // arrange
        await using var host = await StartAsync();
        var before = host.Snapshot();
        var rowsBefore = await host.ReadRowsAsync();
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
        Assert.Equal(rowsBefore, await host.ReadRowsAsync());
        Assert.Equal(1, consumer.Disposals);
        Assert.Empty(host.Runtime.Router.GetInboundByConsumer(consumer));
    }

    [Fact]
    public async Task AddConsumerAsync_Should_ReadTheQueue_When_DispatchEndpointSendsToIt()
    {
        // arrange
        await using var host = await StartAsync(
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
        var endpoint = Assert.IsType<PostgresReceiveEndpoint>(added.Endpoint);
        Assert.Equal("warehouse", endpoint.Queue.Name);
        Assert.Equal(["1"], spy.Received);
    }

    [Fact]
    public async Task AddConsumerAsync_Should_ReadTheQueue_When_SendRouteNamesOne()
    {
        // arrange
        await using var host = await StartAsync(
            bus => bus.AddMessage<ShipOrder>(
                message => message.Send(route => route.ToPostgresQueue("warehouse"))));
        var spy = new Inbox();
        await using var added = await host.AddAsync(Receiver("Receiver", spy));

        // act
        await host.SendAsync(new ShipOrder("1"));
        await spy.WaitAsync();

        // assert
        var endpoint = Assert.IsType<PostgresReceiveEndpoint>(added.Endpoint);
        Assert.Equal("warehouse", endpoint.Queue.Name);
        Assert.Equal(["1"], spy.Received);
    }

    [Fact]
    public async Task AddConsumerAsync_Should_Throw_When_HostEndpointReadsTheQueue()
    {
        // arrange
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await StartAsync(
            bus =>
            {
                bus.Services.AddSingleton(release);
                bus.AddRequestHandler<ShipOrderHandler>();
                bus.AddMessage<ShipOrder>(
                    message => message.Send(route => route.ToPostgresQueue("warehouse")));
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
            + "transport 'postgres'.",
            exception.Message);
        Assert.Equal(before, host.Snapshot());
        // The host reads both in one batch, so their order is not fixed.
        Assert.Equal(["1", "2"], received.Order());
    }

    [Fact]
    public async Task DisposeAsync_Should_LeaveOnlyTheHostHandler_When_EventIsPublished()
    {
        // arrange
        await using var host = await StartAsync();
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
        await using var host = await StartAsync();
        var before = await host.ReadRowsAsync();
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
        Assert.Equal(before, await host.ReadRowsAsync());
    }

    [Fact]
    public async Task AddConsumerAsync_Should_Deliver_When_SameMessageTypeWasAddedAndRemovedBefore()
    {
        // arrange
        await using var host = await StartAsync();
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
        await using var host = await StartAsync();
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
        await using var host = await StartAsync();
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
    public async Task DisposeAsync_Should_DiscardQueuedMessagesBeforeItStops_When_HandlerIsBusy()
    {
        // arrange
        await using var host = await StartAsync();
        var handler = new BlockingHandler();
        var added = await host.AddAsync(
            new TestConsumer(
                InboundRouteKind.Send,
                typeof(ShipOrder),
                context => handler.HandleAsync(context, context.CancellationToken)),
            endpoint => endpoint.MaxConcurrency = 1);
        await host.SendAsync(new ShipOrder("running"));
        await handler.WaitUntilEnteredAsync();
        await host.SendAsync(new ShipOrder("queued"));

        // act
        await added.DisposeAsync();
        var kinds = host.Deliveries
            .Of(MessageDeliveryKind.Discarded, MessageDeliveryKind.ReceiverStopped)
            .Select(fact => fact.Kind)
            .ToArray();

        // assert
        Assert.Equal(
            [
                MessageDeliveryKind.Discarded,
                MessageDeliveryKind.Discarded,
                MessageDeliveryKind.ReceiverStopped
            ],
            kinds);
    }

    [Fact]
    public async Task DisposeAsync_Should_TakeNoLaterMessage_When_OldHandlerIsStillBlocked()
    {
        // arrange
        await using var host = await StartAsync();
        var old = new BlockingHandler();
        var removed = await host.AddAsync(
            new TestConsumer(InboundRouteKind.Send, typeof(ShipOrder), old.HandleAsync),
            endpoint => endpoint.MaxConcurrency = 1);
        await host.SendAsync(new ShipOrder("first"));
        await old.WaitUntilEnteredAsync();
        await removed.DisposeAsync();

        var spy = new Inbox();
        await using var added = await host.AddAsync(Receiver("Receiver", spy));

        // act
        await host.SendAsync(new ShipOrder("second"));
        await spy.WaitAsync();
        old.Release();
        await host.SendAsync(new ShipOrder("third"));
        await spy.WaitAsync();

        // assert
        Assert.Equal(["second", "third"], spy.Received);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_HoldBackAddAndRemove_When_ItWaitsForAHandler()
    {
        // arrange
        await using var host = await StartAsync();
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
        await using var host = await StartAsync();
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
    public async Task AddConsumerAsync_Should_Throw_When_EndpointOfTheSameNameExists()
    {
        // arrange
        await using var host = await StartAsync();
        await using var added = await host.AddAsync(Receiver("First", new Inbox()));
        var before = host.Snapshot();
        var rowsBefore = await host.ReadRowsAsync();

        // act
        var exception = await Record.ExceptionAsync(
            async () => await host.AddAsync(Receiver("Second", new Inbox())));

        // assert
        Assert.IsType<InvalidOperationException>(exception);
        Assert.Equal(
            "The transport 'postgres' already has a receive endpoint with the name "
                + $"'{added.Endpoint.Name}'.",
            exception.Message);
        Assert.Equal(before, host.Snapshot());
        Assert.Equal(rowsBefore, await host.ReadRowsAsync());
    }

    [Fact]
    public async Task AddConsumerAsync_Should_Throw_When_ConsumerWasAddedBefore()
    {
        // arrange
        await using var host = await StartAsync();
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
        await using var host = await StartAsync();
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

    [Fact]
    public async Task AddConsumerAsync_Should_Throw_When_RoutesNeedTwoEndpoints()
    {
        // arrange
        await using var host = await StartAsync();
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
        await using var host = await StartAsync(
            bus =>
            {
                bus.AddMessage<OrderPlaced>(
                    message => message.Publish(route => route.ToPostgresQueue("placed")));
                bus.AddMessage<OrderShipped>(
                    message => message.Publish(route => route.ToPostgresQueue("shipped")));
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
        await using var host = await StartAsync();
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
        await using var host = await StartAsync();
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
    public async Task AddConsumerAsync_Should_Throw_When_RuntimeIsNotRunning()
    {
        // arrange
        var runtime = PostgresBusFixture.CreateRuntime(_ => { });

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
    public async Task AddConsumerAsync_Should_UseThePublishingTransport_When_TwoAreRegistered()
    {
        // arrange
        await using var database = await CreateDatabaseAsync();
        await using var host = await StartAsync(
            database,
            bus => bus
                .AddMessage<OrderShipped>(
                    message => message.Publish(
                        route => route.ToPostgresTopic("other", "shipped")))
                .AddPostgres(
                    transport => transport
                        .Name("other")
                        .Schema("other")
                        .ConnectionString(database.ConnectionString)),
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
        await using var host = await StartAsync(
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
        await using var host = await StartAsync(
            configureTransport: transport =>
            {
                transport.BindExplicitly();
                transport.Endpoint("orders").Handler<OrderPlacedHandler>();
            });
        // The topic of a publish before the add is one that the bus does not provision.
        await host.PublishAsync(new OrderShipped("0"));
        var spy = new Inbox();
        await using var added = await host.AddAsync(Subscriber<OrderShipped>("Spy", spy));

        // act
        await host.PublishAsync(new OrderShipped("1"));
        await spy.WaitAsync();

        // assert
        Assert.Equal(["1"], spy.Received);
    }

    [Fact]
    public async Task DisposeAsync_Should_KeepTheEmptyQueue_When_AnotherHostCreatedIt()
    {
        // arrange
        await using var database = await CreateDatabaseAsync();
        await using var other = await StartAsync(
            database,
            configureTransport: transport => transport.DeclareQueue("warehouse"));
        await using var host = await StartAsync(
            database,
            bus => bus.AddMessage<ShipOrder>(
                message => message.Send(route => route.ToPostgresQueue("warehouse"))));
        var rowsBefore = await host.ReadRowsAsync();
        var added = await host.AddAsync(Receiver("Receiver", new Inbox()));
        await host.SendAsync(new ShipOrder("later"), DateTimeOffset.UtcNow.AddHours(1));
        var waiting = await host.CountMessagesAsync("warehouse");

        // act
        await added.DisposeAsync();

        // assert
        Assert.Equal(1, waiting);
        Assert.Equal(0, await host.CountMessagesAsync("warehouse"));
        Assert.Equal(rowsBefore, await host.ReadRowsAsync());
        Assert.Single(host.Deliveries.Of(MessageDeliveryKind.Discarded));
    }

    [Fact]
    public async Task AddConsumerAsync_Should_KeepTheWaitingMessage_When_ItFailsBeforeTheStart()
    {
        // arrange
        await using var host = await StartAsync(
            bus => bus.AddMessage<ShipOrder>(
                message => message.Send(route => route.ToPostgresQueue("warehouse"))));
        await host.SendAsync(new ShipOrder("1"));

        // act
        var exception = await Record.ExceptionAsync(
            async () => await host.AddAsync(
                Receiver("Receiver", new Inbox()),
                configuration => configuration.ReceivePipelineModifiers.Add(
                    _ => throw new NotImplementedException())));

        // assert
        Assert.IsType<NotImplementedException>(exception);
        Assert.Equal(1, await host.CountMessagesAsync("warehouse"));
    }

    [Fact]
    public async Task DisposeAsync_Should_LeaveTheQueueAsItWas_When_TemporaryEndpointReadIt()
    {
        // arrange
        await using var host = await StartAsync(
            bus => bus.AddMessage<ShipOrder>(
                message => message.Send(route => route.ToPostgresQueue("warehouse"))));
        var before = host.Snapshot();
        var rowBefore = await host.ReadQueueRowAsync("warehouse");
        var added = await host.AddAsync(
            Receiver("Receiver", new Inbox()),
            configuration => configuration.IsTemporary = true);

        // act
        await added.DisposeAsync();
        await host.EvictAndRecoverAsync();

        // assert
        Assert.Equal(rowBefore, await host.ReadQueueRowAsync("warehouse"));
        Assert.Equal(before, host.Snapshot());
    }

    [Fact]
    public async Task AddConsumerAsync_Should_LeaveTheQueueAsItWas_When_TemporaryAddFails()
    {
        // arrange
        await using var host = await StartAsync(
            bus => bus.AddMessage<ShipOrder>(
                message => message.Send(route => route.ToPostgresQueue("warehouse"))));
        var before = host.Snapshot();
        var rowBefore = await host.ReadQueueRowAsync("warehouse");

        // act
        var exception = await Record.ExceptionAsync(
            async () => await host.AddAsync(
                Receiver("Receiver", new Inbox()),
                configuration =>
                {
                    configuration.IsTemporary = true;
                    configuration.ReceivePipelineModifiers.Add(
                        _ => throw new NotImplementedException());
                }));
        await host.EvictAndRecoverAsync();

        // assert
        Assert.IsType<NotImplementedException>(exception);
        Assert.Equal(rowBefore, await host.ReadQueueRowAsync("warehouse"));
        Assert.Equal(before, host.Snapshot());
    }

    [Fact]
    public async Task AddConsumerAsync_Should_WriteTheDeclaredSubscriptions_When_NotAutoProvisioned()
    {
        // arrange
        await using var host = await StartAsync(
            bus => bus.AddMessage<ShipOrder>(
                message => message.Send(route => route.ToPostgresQueue("warehouse"))),
            transport =>
            {
                transport.AutoProvision(false);
                transport.DeclareTopic("news");
                transport.DeclareQueue("warehouse");
                transport.DeclareSubscription("news", "warehouse");
            });
        var namesBefore = await host.ReadNamesAsync();
        var added = await host.AddAsync(Receiver("Receiver", new Inbox()));
        var namesDuring = await host.ReadNamesAsync();

        // act
        await added.DisposeAsync();

        // assert
        Assert.Contains("subscription news > warehouse", namesDuring);
        Assert.Equal(namesBefore, await host.ReadNamesAsync());
    }

    [Fact]
    public async Task DisposeAsync_Should_NotLetTheQueueComeBack_When_EvictionRecoveryFollows()
    {
        // arrange
        await using var host = await StartAsync();
        var before = host.Snapshot();
        var namesBefore = await host.ReadNamesAsync();
        var added = await host.AddAsync(Subscriber<OrderPlaced>("Spy", new Inbox()));
        await added.DisposeAsync();

        // act
        await host.EvictAndRecoverAsync();

        // assert
        Assert.Equal(before, host.Snapshot());
        Assert.Equal(namesBefore, await host.ReadNamesAsync());
    }

    [Fact]
    public async Task DisposeAsync_Should_NotLetTheQueueComeBack_When_RecoveryRunsAtTheSameTime()
    {
        // arrange
        await using var host = await StartAsync();
        var namesBefore = await host.ReadNamesAsync();
        var hostQueue = host.HandlerQueueName();
        var added = await host.AddAsync(Receiver("Receiver", new Inbox()));
        // The removal discards this message, which is where the gate holds it.
        await host.SendAsync(new ShipOrder("1"), DateTimeOffset.UtcNow.AddHours(1));
        // The recovery stops at this row, before it reaches what was added.
        await using var rowLock = await host.LockQueueRowAsync(hostQueue);
        host.Gate.Close();
        var removal = Task.Run(async () => await added.DisposeAsync(), TestToken);
        await host.Gate.WaitUntilEnteredAsync();

        // act
        var recovery = host.Transport.RecoverFromEvictionAsync(TestToken);
        host.Gate.Open();
        await removal.WaitAsync(s_timeout, TestToken);
        await rowLock.DisposeAsync();
        await recovery.WaitAsync(s_timeout, TestToken);

        // assert
        Assert.Equal(namesBefore, await host.ReadNamesAsync());
    }

    [Fact]
    public async Task RecoverFromEvictionAsync_Should_RestoreTheAddedRows_When_NotAutoProvisioned()
    {
        // arrange
        await using var host = await StartAsync(
            configureTransport: transport => transport.AutoProvision(false));
        var inbox = new Inbox();
        await using var added = await host.AddAsync(
            Receiver("Receiver", inbox),
            configuration => configuration.IsTemporary = true);
        var namesBefore = await host.ReadNamesAsync();
        // The queue of a temporary endpoint and its subscription go with the eviction.
        await host.ExecuteAsync("DELETE FROM mocha_consumers");
        var namesEvicted = await host.ReadNamesAsync();

        // act
        await host.Transport.RecoverFromEvictionAsync(TestToken);
        await host.SendAsync(new ShipOrder("1"));
        await inbox.WaitAsync();

        // assert
        Assert.NotEqual(namesBefore, namesEvicted);
        Assert.Equal(namesBefore, await host.ReadNamesAsync());
        Assert.Equal(["1"], inbox.Received);
    }

    [Fact]
    public async Task DisposeAsync_Should_DeleteTheRows_When_RecoveryInsertedThemAgain()
    {
        // arrange
        await using var host = await StartAsync();
        var namesBefore = await host.ReadNamesAsync();
        var added = await host.AddAsync(
            Receiver("Receiver", new Inbox()),
            configuration => configuration.IsTemporary = true);
        await host.EvictAndRecoverAsync();

        // act
        await added.DisposeAsync();

        // assert
        Assert.Equal(namesBefore, await host.ReadNamesAsync());
    }

    [Fact]
    public async Task AddConsumerAsync_Should_ApplyTheEndpointDefaults_When_TransportSetsThem()
    {
        // arrange
        await using var host = await StartAsync(
            configureTransport: transport => transport.ConfigureDefaults(
                defaults => defaults.Endpoint.MaxConcurrency = 3));

        // act
        await using var added = await host.AddAsync(Receiver("Receiver", new Inbox()));

        // assert
        var maxConcurrency = typeof(PostgresReceiveEndpoint)
            .GetField("_maxConcurrency", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(added.Endpoint);
        Assert.Equal(3, maxConcurrency);
    }

    [Fact]
    public void AddQueue_Should_LeaveTheReadListsAsTheyWere_When_TheyAreEnumerated()
    {
        // arrange
        var (_, _, topology) = PostgresBusFixture.CreateTopology(_ => { });
        topology.AddTopic(new PostgresTopicConfiguration { Name = "orders" });
        topology.AddQueue(new PostgresQueueConfiguration { Name = "orders" });
        topology.AddSubscription(
            new PostgresSubscriptionConfiguration { Source = "orders", Destination = "orders" });

        // act
        var exception = Record.Exception(
            () =>
            {
                foreach (var queue in topology.Queues)
                {
                    topology.AddQueue(
                        new PostgresQueueConfiguration { Name = queue.Name + "-added" });
                }

                foreach (var topic in topology.Topics)
                {
                    topology.AddTopic(
                        new PostgresTopicConfiguration { Name = topic.Name + "-added" });
                }

                foreach (var subscription in topology.Subscriptions)
                {
                    topology.AddSubscription(
                        new PostgresSubscriptionConfiguration
                        {
                            Source = subscription.Source.Name + "-added",
                            Destination = subscription.Destination.Name + "-added"
                        });
                }
            });

        // assert
        Assert.Null(exception);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_Complete_When_QueuesAreAddedAndRemovedMeanwhile()
    {
        // arrange
        await using var host = await StartAsync();
        var namesBefore = await host.ReadNamesAsync();
        var changes = Task.Run(
            async () =>
            {
                for (var i = 0; i < 20; i++)
                {
                    await using var added =
                        await host.AddAsync(Receiver("Receiver", new Inbox()));
                }
            },
            TestToken);

        // act
        // The call of the transport does not wait for an add or a remove, unlike the runtime.
        do
        {
            await host.Transport.ClearMessagesAsync(TestToken);
        }
        while (!changes.IsCompleted);

        await changes.WaitAsync(s_timeout, TestToken);

        // assert
        Assert.Equal(namesBefore, await host.ReadNamesAsync());
    }

    private static void ForwardFailures(ReceiveEndpointConfiguration configuration)
    {
        configuration.Features.GetOrSet<ReceiveFaultEndpointFeature>().Address =
            new Uri("postgres:q/spy_error");
        configuration.Features.GetOrSet<ReceiveSkippedEndpointFeature>().Address =
            new Uri("postgres:q/spy_skipped");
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

    private Task<DatabaseContext> CreateDatabaseAsync()
        => fixture.CreateDatabaseAsync($"runtime_{Guid.NewGuid():N}");

    private async Task<TestHost> StartAsync(
        Action<IMessageBusHostBuilder>? configure = null,
        Action<IPostgresMessagingTransportDescriptor>? configureTransport = null)
    {
        var database = await CreateDatabaseAsync();
        var host = await StartAsync(database, configure, configureTransport);
        host.Own(database);
        return host;
    }

    private static async Task<TestHost> StartAsync(
        DatabaseContext database,
        Action<IMessageBusHostBuilder>? configure = null,
        Action<IPostgresMessagingTransportDescriptor>? configureTransport = null)
    {
        var inbox = new Inbox();
        var deliveries = new DeliveryRecorder();
        var gate = new DiscardGate();
        var services = new ServiceCollection()
            .AddSingleton(inbox)
            .AddSingleton<IMessagingDiagnosticEventListener>(deliveries)
            .AddSingleton<IMessagingDiagnosticEventListener>(gate);
        var builder = services.AddMessageBus().AddEventHandler<OrderPlacedHandler>();
        configure?.Invoke(builder);
        builder.AddPostgres(transport =>
        {
            transport.ConnectionString(database.ConnectionString);
            configureTransport?.Invoke(transport);
        });

        return new TestHost(
            database.ConnectionString,
            await builder.BuildTestBusAsync(),
            inbox,
            deliveries,
            gate);
    }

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

    private sealed class RowLock(NpgsqlConnection connection, NpgsqlTransaction transaction)
        : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    /// <summary>
    /// Once closed, holds back whoever reports a discarded message until it is opened.
    /// </summary>
    private sealed class DiscardGate : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly ManualResetEventSlim _open = new(initialState: true);
        private readonly TaskCompletionSource _entered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == MessageDeliveryKind.Discarded && !_open.IsSet)
            {
                _entered.TrySetResult();
                _open.Wait(s_timeout);
            }
        }

        public void Close() => _open.Reset();

        public void Open() => _open.Set();

        public Task WaitUntilEnteredAsync() => _entered.Task.WaitAsync(s_timeout, TestToken);
    }

    private sealed class TestHost(
        string connectionString,
        TestBus bus,
        Inbox inbox,
        DeliveryRecorder deliveries,
        DiscardGate gate) : IAsyncDisposable
    {
        private DatabaseContext? _database;

        public Inbox Inbox => inbox;

        public DeliveryRecorder Deliveries => deliveries;

        public DiscardGate Gate => gate;

        public MessagingRuntime Runtime
            => (MessagingRuntime)bus.Provider.GetRequiredService<IMessagingRuntime>();

        public PostgresMessagingTransport Transport
            => Runtime.Transports
                .OfType<PostgresMessagingTransport>()
                .Single(transport => transport.Name != "other");

        public PostgresMessagingTopology Topology
            => (PostgresMessagingTopology)Transport.Topology;

        /// <summary>
        /// Drops the database together with this host.
        /// </summary>
        public void Own(DatabaseContext database) => _database = database;

        public ValueTask<RuntimeConsumer> AddAsync(
            Consumer consumer,
            Action<ReceiveEndpointConfiguration>? configure = null)
            => Runtime.AddConsumerAsync(consumer, configure, TestToken);

        public Task ClearAsync()
            => Runtime.ClearMessagesAsync(TestToken).AsTask().WaitAsync(s_timeout, TestToken);

        public async Task PublishAsync<T>(T message) where T : notnull
        {
            await using var scope = bus.Provider.CreateAsyncScope();
            await scope.ServiceProvider
                .GetRequiredService<IMessageBus>()
                .PublishAsync(message, TestToken);
        }

        public async Task SendAsync<T>(T message, DateTimeOffset? scheduledTime = null)
            where T : notnull
        {
            await using var scope = bus.Provider.CreateAsyncScope();
            await scope.ServiceProvider
                .GetRequiredService<IMessageBus>()
                .SendAsync(
                    message,
                    new SendOptions { ScheduledTime = scheduledTime },
                    TestToken);
        }

        public async Task<Quote> RequestQuoteAsync(CancellationToken cancellationToken)
        {
            await using var scope = bus.Provider.CreateAsyncScope();
            return await scope.ServiceProvider
                .GetRequiredService<IMessageBus>()
                .RequestAsync(new GetQuote(), cancellationToken)
                .AsTask()
                .WaitAsync(s_timeout, TestToken);
        }

        public async Task RequestShippingAsync()
        {
            await using var scope = bus.Provider.CreateAsyncScope();
            await scope.ServiceProvider
                .GetRequiredService<IMessageBus>()
                .RequestAsync(new ShipOrder("1"), TestToken)
                .AsTask()
                .WaitAsync(s_timeout, TestToken);
        }

        /// <summary>
        /// Lets the other hosts evict this host, and runs its recovery.
        /// </summary>
        public async Task EvictAndRecoverAsync()
        {
            await ExecuteAsync("DELETE FROM mocha_consumers");
            await Transport.RecoverFromEvictionAsync(TestToken);
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(TestToken);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(TestToken);
        }

        /// <summary>
        /// Returns the rows of the queues and subscriptions, without the time of their last
        /// change.
        /// </summary>
        public Task<string[]> ReadRowsAsync()
            => ReadAsync(
                """
                SELECT 'queue ' || (to_jsonb(q) - 'updated')::text FROM mocha_queue q
                UNION ALL
                SELECT 'subscription ' || (to_jsonb(s) - 'updated')::text
                FROM mocha_queue_subscription s
                ORDER BY 1
                """);

        /// <summary>
        /// Returns the names of the queues and subscriptions, which a recovery keeps while it
        /// can change the ids.
        /// </summary>
        public Task<string[]> ReadNamesAsync()
            => ReadAsync(
                """
                SELECT 'queue ' || name FROM mocha_queue
                UNION ALL
                SELECT 'subscription ' || t.name || ' > ' || q.name
                FROM mocha_queue_subscription s
                JOIN mocha_topic t ON t.id = s.source_id
                JOIN mocha_queue q ON q.id = s.destination_id
                ORDER BY 1
                """);

        /// <summary>
        /// Returns the row of a queue, without the time of its last change.
        /// </summary>
        public async Task<string> ReadQueueRowAsync(string queueName)
            => (await ReadRowsAsync()).Single(row => row.Contains($"\"{queueName}\""));

        public async Task<long> CountMessagesAsync(string queueName)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(TestToken);
            await using var command = new NpgsqlCommand(
                """
                SELECT COUNT(*) FROM mocha_message m
                JOIN mocha_queue q ON q.id = m.queue_id
                WHERE q.name = @name
                """,
                connection);
            command.Parameters.AddWithValue("name", queueName);

            return (long)(await command.ExecuteScalarAsync(TestToken))!;
        }

        /// <summary>
        /// Gets the queue of the handler that the host itself has.
        /// </summary>
        public string HandlerQueueName()
            => Transport.ReceiveEndpoints
                .OfType<PostgresReceiveEndpoint>()
                .Single(endpoint => endpoint.Kind == ReceiveEndpointKind.Default)
                .Queue.Name;

        /// <summary>
        /// Locks the row of a queue until the returned lock is disposed.
        /// </summary>
        public async Task<IAsyncDisposable> LockQueueRowAsync(string queueName)
        {
            var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(TestToken);
            var transaction = await connection.BeginTransactionAsync(TestToken);
            await using var command = new NpgsqlCommand(
                "SELECT id FROM mocha_queue WHERE name = @name FOR UPDATE",
                connection);
            command.Parameters.AddWithValue("name", queueName);
            await command.ExecuteNonQueryAsync(TestToken);

            return new RowLock(connection, transaction);
        }

        /// <summary>
        /// Returns the routes, endpoints, queues and links that the bus has now.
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
                    Queues = Topology.Queues.Select(queue => new { queue.Name, queue.AutoDelete }),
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

        private async Task<string[]> ReadAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(TestToken);
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync(TestToken);
            var rows = new List<string>();

            while (await reader.ReadAsync(TestToken))
            {
                rows.Add(reader.GetString(0));
            }

            return [.. rows];
        }

        public async ValueTask DisposeAsync()
        {
            gate.Open();
            await bus.DisposeAsync();

            if (_database is not null)
            {
                await _database.DisposeAsync();
            }
        }
    }
}
