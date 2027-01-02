using System.Reflection;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;
using Mocha.Sagas;
using Mocha.Transport.InMemory;

namespace Mocha.Testing.Tests.Harness;

public sealed class HarnessTextTests
{
    private static CancellationToken CT => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ToString_Should_SayThatNothingWasRecorded_When_TheHarnessIsEmpty()
    {
        // arrange
        await using var provider = await StartAsync(static _ => { });

        // act
        var text = HarnessOf(provider).ToString();

        // assert
        Assert.Equal("Nothing was recorded.", text);
    }

    [Fact]
    public void ToString_Should_NotThrow_When_ATransportDoesNotReportQueueDeliveries()
    {
        // arrange
        using var provider = new ServiceCollection()
            .AddSingleton(
                DispatchProxy
                    .Create<IMessagingRuntime, OutgoingListTests.UncountedRuntime>())
            .BuildServiceProvider();
        var harness = new MessageBusTestHarness(provider, new HarnessRecorder());

        // act
        var text = harness.ToString();

        // assert
        Assert.Equal("Nothing was recorded.", text);
    }

    [Fact]
    public async Task ToString_Should_RenderTheTree_When_HandlersPublishAndFail()
    {
        // arrange
        await using var provider = await StartAsync(
            bus =>
            {
                bus.Services.AddSingleton(new Script { FailingCall = 1 });
                bus.AddResilience(
                    policy => policy
                        .On<InvalidOperationException>()
                        .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant));
                bus.AddEventHandler<InvoiceHandler>();
                bus.AddEventHandler<OrderPlacedHandler>();
            });
        await PublishAsync(provider, new OrderPlaced("A1"));
        await HarnessOf(provider).WaitUntilIdleAsync(CT);

        // act
        var text = HarnessOf(provider).ToString();

        // assert
        Assert.Equal(
            "HarnessTextTests.OrderPlaced  published\n"
            + "  {\"OrderId\":\"A1\"}\n"
            + "├─ InvoiceHandler  failed, attempt 1\n"
            + "│    System.InvalidOperationException: No address.\n"
            + "├─ InvoiceHandler  consumed, attempt 2\n"
            + "└─ OrderPlacedHandler  consumed, attempt 1\n"
            + "   └─ HarnessTextTests.OrderShipped  published\n"
            + "        {\"OrderId\":\"A1\"}",
            text);
    }

    [Fact]
    public async Task ToString_Should_SayThatTheMessageWasSkipped_When_NoHandlerMatched()
    {
        // arrange
        await using var provider = await StartAsync(
            bus => bus.AddEventHandler<OrderPlacedHandler>());
        var queue = provider
            .GetRequiredService<IMessagingRuntime>()
            .Transports
            .Single()
            .ReceiveEndpoints
            .Single(e => e.Kind == ReceiveEndpointKind.Default)
            .Source
            .Address;
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider
            .GetRequiredService<IMessageBus>()
            .SendAsync(new OrderShipped("A1"), new SendOptions { Endpoint = queue }, CT);
        await HarnessOf(provider).WaitUntilIdleAsync(CT);

        // act
        var text = HarnessOf(provider).ToString();

        // assert
        Assert.Equal(
            "HarnessTextTests.OrderShipped  sent\n"
            + "  {\"OrderId\":\"A1\"}\n"
            + "└─ skipped, no handler matched",
            text);
    }

    [Fact]
    public async Task ToString_Should_PlaceTheRequestAndTheReplyBelowTheirSenders_When_Answered()
    {
        // arrange
        await using var provider = await StartAsync(
            bus =>
            {
                bus.AddEventHandler<ChargingHandler>();
                bus.AddRequestHandler<ChargeCardHandler>();
            });
        await PublishAsync(provider, new OrderPlaced("A1"));
        await HarnessOf(provider).WaitUntilIdleAsync(CT);

        // act
        var text = HarnessOf(provider).ToString();

        // assert
        Assert.Equal(
            "HarnessTextTests.OrderPlaced  published\n"
            + "  {\"OrderId\":\"A1\"}\n"
            + "└─ ChargingHandler  consumed, attempt 1\n"
            + "   └─ HarnessTextTests.ChargeCard  requested\n"
            + "        {\"OrderId\":\"A1\"}\n"
            + "      └─ ChargeCardHandler  consumed, attempt 1\n"
            + "         └─ HarnessTextTests.CardCharged  replied\n"
            + "              {\"OrderId\":\"A1\"}",
            text);
    }

    [Fact]
    public async Task ToString_Should_PlaceWhatWasSentBelowTheLastAttempt_When_EachAttemptSends()
    {
        // arrange
        await using var provider = await StartAsync(
            bus =>
            {
                bus.Services.AddSingleton(new Script { FailingCall = 1 });
                bus.AddResilience(
                    policy => policy
                        .On<InvalidOperationException>()
                        .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant));
                bus.AddEventHandler<ShippingBeforeInvoiceHandler>();
            });
        await PublishAsync(provider, new OrderPlaced("A1"));
        await HarnessOf(provider).WaitUntilIdleAsync(CT);

        // act
        var text = HarnessOf(provider).ToString();

        // assert
        Assert.Equal(
            "HarnessTextTests.OrderPlaced  published\n"
            + "  {\"OrderId\":\"A1\"}\n"
            + "├─ ShippingBeforeInvoiceHandler  failed, attempt 1\n"
            + "│    System.InvalidOperationException: No address.\n"
            + "└─ ShippingBeforeInvoiceHandler  consumed, attempt 2\n"
            + "   ├─ HarnessTextTests.OrderShipped  published\n"
            + "   │    {\"OrderId\":\"A1\"}\n"
            + "   └─ HarnessTextTests.OrderShipped  published\n"
            + "        {\"OrderId\":\"A1\"}",
            text);
    }

    [Fact]
    public async Task ToString_Should_GiveTheSameText_When_SiblingsThatDifferBelowSwapPlaces()
    {
        // arrange
        async Task<string> RunAsync(int failingCall)
        {
            await using var provider = await StartAsync(
                bus =>
                {
                    bus.Services.AddSingleton(new Script { FailingCall = failingCall });
                    bus.AddEventHandler<ScriptedHandler>();
                });

            for (var i = 0; i < 2; i++)
            {
                await PublishAsync(provider, new OrderPlaced("A1"));
                await HarnessOf(provider).WaitUntilIdleAsync(CT);
            }

            return HarnessOf(provider).ToString();
        }

        // act
        var failedFirst = await RunAsync(failingCall: 1);
        var failedLast = await RunAsync(failingCall: 2);

        // assert
        Assert.Equal(
            "HarnessTextTests.OrderPlaced  published\n"
            + "  {\"OrderId\":\"A1\"}\n"
            + "└─ ScriptedHandler  consumed, attempt 1\n"
            + "HarnessTextTests.OrderPlaced  published\n"
            + "  {\"OrderId\":\"A1\"}\n"
            + "└─ ScriptedHandler  failed, attempt 1\n"
            + "     System.InvalidOperationException: No address.",
            failedFirst);
        Assert.Equal(failedFirst, failedLast);
    }

    [Theory]
    [InlineData("application/json", "{\n  \"note\": \"é <1>\"\n}", "\n  {\"note\":\"é <1>\"}")]
    [InlineData("application/xml", "{}", "")]
    [InlineData("application/json", "{", "")]
    [InlineData("application/json", "\"\\uD800\"", "")]
    public async Task ToString_Should_PrintTheBodyOnOneLine_When_ItIsReadableJson(
        string contentType,
        string body,
        string content)
    {
        // arrange
        await using var provider = await StartAsync(
            bus => bus.UseDispatch(
                new DispatchMiddlewareConfiguration(
                    (_, next) => context =>
                    {
                        context.Envelope = new MessageEnvelope(context.Envelope!)
                        {
                            ContentType = contentType,
                            Body = Encoding.UTF8.GetBytes(body)
                        };
                        return next(context);
                    },
                    "Rewrite"),
                after: "Serialization"));
        await PublishAsync(provider, new OrderPlaced("A1"));
        await HarnessOf(provider).WaitUntilIdleAsync(CT);

        // act
        var text = HarnessOf(provider).ToString();

        // assert
        Assert.Equal("HarnessTextTests.OrderPlaced  published" + content, text);
    }

    [Fact]
    public async Task ToString_Should_SayHowEachMessageLeft_When_ItIsSentOrScheduled()
    {
        // arrange
        await using var provider = await StartAsync(
            bus => bus.AddRequestHandler<ShipOrderHandler>());
        await using (var scope = provider.CreateAsyncScope())
        {
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            await bus.SendAsync(new ShipOrder("A1"), CT);
            await bus.ScheduleSendAsync(
                new ShipOrder("A2"),
                DateTimeOffset.UtcNow.AddDays(1),
                CT);
        }

        await HarnessOf(provider).WaitUntilIdleAsync(CT);

        // act
        var text = HarnessOf(provider).ToString();

        // assert
        Assert.Equal(
            "HarnessTextTests.ShipOrder  scheduled\n"
            + "  {\"OrderId\":\"A2\"}\n"
            + "HarnessTextTests.ShipOrder  sent\n"
            + "  {\"OrderId\":\"A1\"}\n"
            + "└─ ShipOrderHandler  consumed, attempt 1",
            text);
    }

    [Fact]
    public void Render_Should_SayReceived_When_NoBusCallOfTheHostSentTheMessage()
    {
        // arrange
        var recorder = new HarnessRecorder();
        recorder.Record(
            new HarnessEvent
            {
                Stage = HarnessStage.Delivery,
                Delivery = MessageDeliveryKind.DeadLettered,
                MessageId = "m1",
                Envelope = new MessageEnvelope
                {
                    MessageId = "m1",
                    MessageType = "order-placed",
                    ContentType = "application/json",
                    Body = "{}"u8.ToArray()
                }
            });

        // act
        var text = recorder.Render();

        // assert
        Assert.Equal("order-placed  received\n  {}\n└─ moved to the error queue", text);
    }

    [Fact]
    public async Task Render_Should_KeepTheMessage_When_ItNamesItselfAsItsCause()
    {
        // arrange
        await using var provider = await StartAsync(
            bus => bus.AddEventHandler<OrderPlacedHandler>());
        var sender = ((MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>())
            .Consumers
            .Single(c => c.Identity == typeof(OrderPlacedHandler));
        // A handler forwards a message of another host and keeps its id.
        var forwarded = new OutgoingMessage(
            0,
            OutgoingKind.Published,
            new OrderShipped("A1"),
            new MessageEnvelope { MessageId = "m1", CausationId = "m1" },
            sender,
            ViaOutbox: false);
        var consumed = new AttemptEntry(
            AttemptKind.Consumed,
            new HarnessEvent
            {
                Stage = HarnessStage.Delivery,
                MessageId = "m1",
                Consumer = sender
            },
            Message: null,
            Envelope: null,
            typeof(OrderPlacedHandler),
            Attempt: 1,
            Exception: null);

        // act
        var text = HarnessText.Render([forwarded], [consumed], new HarnessTree());

        // assert
        Assert.Equal(
            "HarnessTextTests.OrderShipped  published\n"
            + "└─ OrderPlacedHandler  consumed, attempt 1",
            text);
    }

    [Fact]
    public async Task Render_Should_StartANewTree_When_AChainIsLongerThanFiftyMessages()
    {
        // arrange
        await using var provider = await StartAsync(
            bus => bus.AddEventHandler<OrderPlacedHandler>());
        var sender = ((MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>())
            .Consumers
            .Single(c => c.Identity == typeof(OrderPlacedHandler));
        // The handler of each message sends the next one.
        var sent = Enumerable
            .Range(0, 120)
            .Select(
                i => new OutgoingMessage(
                    i,
                    OutgoingKind.Published,
                    new OrderShipped("A1"),
                    new MessageEnvelope
                    {
                        MessageId = $"m{i}",
                        CausationId = $"m{i - 1}",
                        ContentType = "application/json",
                        Body = Encoding.UTF8.GetBytes($"{{\"n\":{i}}}")
                    },
                    sender,
                    ViaOutbox: false))
            .ToArray();
        var consumed = sent
            .Select(
                m => new AttemptEntry(
                    AttemptKind.Consumed,
                    new HarnessEvent
                    {
                        Stage = HarnessStage.Delivery,
                        MessageId = m.Envelope.MessageId,
                        Consumer = sender
                    },
                    Message: null,
                    Envelope: null,
                    typeof(OrderPlacedHandler),
                    Attempt: 1,
                    Exception: null))
            .ToArray();

        // act
        var lines = HarnessText.Render(sent, consumed, new HarnessTree()).Split('\n');

        // assert
        Assert.Equal(
            Enumerable.Range(0, 120).Select(i => $"{{\"n\":{i}}}").Order(),
            lines.Select(l => l.TrimStart()).Where(l => l.StartsWith('{')).Order());
        Assert.Equal(3, lines.Count(l => l.StartsWith("HarnessTextTests.OrderShipped")));
        // The line of the attempt of the fiftieth message of a tree.
        Assert.Equal(297, lines.Max(l => l.Length - l.TrimStart(' ', '└', '─').Length));
    }

    [Fact]
    public async Task ToString_Should_NotThrow_When_TheExceptionMessageCannotBeRead()
    {
        // arrange
        await using var provider = await StartAsync(
            bus => bus.AddEventHandler<UnreadableFailureHandler>());
        await PublishAsync(provider, new OrderPlaced("A1"));
        await HarnessOf(provider).WaitUntilIdleAsync(CT);

        // act
        var text = HarnessOf(provider).ToString();

        // assert
        Assert.Equal(
            "HarnessTextTests.OrderPlaced  published\n"
            + "  {\"OrderId\":\"A1\"}\n"
            + "└─ UnreadableFailureHandler  failed, attempt 1\n"
            + "     Mocha.Testing.Tests.Harness.HarnessTextTests.UnreadableException: "
            + "(the exception message cannot be read)",
            text);
    }

    [Fact]
    public async Task ToString_Should_EndEveryLineWithALineFeed_When_AnExceptionHasSeveralLines()
    {
        // arrange
        await using var provider = await StartAsync(
            bus => bus.AddEventHandler<SeveralLinesHandler>());
        await PublishAsync(provider, new OrderPlaced("A1"));
        await HarnessOf(provider).WaitUntilIdleAsync(CT);

        // act
        var text = HarnessOf(provider).ToString();

        // assert
        Assert.Equal(
            "HarnessTextTests.OrderPlaced  published\n"
            + "  {\"OrderId\":\"A1\"}\n"
            + "└─ SeveralLinesHandler  failed, attempt 1\n"
            + "     System.InvalidOperationException: No address.\n"
            + "     No name.",
            text);
    }

    [Fact]
    public async Task ToString_Should_LeaveOutTheContent_When_TheMessageIsOneOfTheBus()
    {
        // arrange
        // The timeout of a saga holds the id that the bus gave the saga.
        await using var provider = await StartAsync(
            bus =>
            {
                bus.Services.AddInMemorySagas();
                bus.AddSaga<ShippingSaga>();
            });
        await PublishAsync(provider, new OrderPlaced("A1"));
        await HarnessOf(provider).WaitUntilIdleAsync(CT);

        // act
        var text = HarnessOf(provider).ToString();

        // assert
        Assert.Equal(
            "HarnessTextTests.OrderPlaced  published\n"
            + "  {\"OrderId\":\"A1\"}\n"
            + "└─ shipping-saga  consumed, attempt 1\n"
            + "     moved from __Initial to Waiting\n"
            + "   └─ SagaTimedOutEvent  scheduled",
            text);
    }

    [Fact]
    public async Task ToString_Should_GiveADroppedMessageNoLine_When_NoHandlerRan()
    {
        // arrange
        var signals = new DeliverySignals();
        await using var provider = await StartAsync(
            bus =>
            {
                bus.AddDiagnosticEventListener(signals);
                bus.AddEventHandler<OrderPlacedHandler>();
                bus.UseReceive(
                    new ReceiveMiddlewareConfiguration(
                        static (_, _) => static _
                            => throw new InvalidOperationException("broken"),
                        "Broken"));
            });
        await PublishAsync(provider, new OrderPlaced("A1"));
        await signals.SeenAsync(MessageDeliveryKind.Discarded, CT);
        await HarnessOf(provider).WaitUntilIdleAsync(CT);

        // act
        var text = HarnessOf(provider).ToString();

        // assert
        Assert.Equal("HarnessTextTests.OrderPlaced  published\n  {\"OrderId\":\"A1\"}", text);
    }

    [Fact]
    public async Task Verify_Should_Throw_When_ToStringShowedTheFailure()
    {
        // arrange
        await using var provider = await StartAsync(
            bus => bus.AddEventHandler<SeveralLinesHandler>());
        await PublishAsync(provider, new OrderPlaced("A1"));
        await HarnessOf(provider).WaitUntilIdleAsync(CT);
        var text = HarnessOf(provider).ToString();

        // act
        var error = Record.Exception(HarnessOf(provider).Verify);

        // assert
        Assert.Equal(
            "HarnessTextTests.OrderPlaced  published\n"
            + "  {\"OrderId\":\"A1\"}\n"
            + "└─ SeveralLinesHandler  failed, attempt 1\n"
            + "     System.InvalidOperationException: No address.\n"
            + "     No name.",
            text);
        Assert.IsType<MessageBusTestHarnessException>(error);
    }

    [Fact]
    public async Task ToString_Should_ShowWhatWasRecorded_When_AHandlerIsHeld()
    {
        // arrange
        var gate = new Gate();
        await using var provider = await StartAsync(
            bus =>
            {
                bus.Services.AddSingleton(gate);
                bus.AddEventHandler<ShipsThenWaitsHandler>();
            });
        await PublishAsync(provider, new OrderPlaced("A1"));
        await gate.Reached.Task.WaitAsync(CT);

        // act
        var text = HarnessOf(provider).ToString();

        // assert
        // The attempt has not ended, so what it sent is not below it yet.
        Assert.Equal(
            "HarnessTextTests.OrderPlaced  published\n"
            + "  {\"OrderId\":\"A1\"}\n"
            + "HarnessTextTests.OrderShipped  published\n"
            + "  {\"OrderId\":\"A1\"}",
            text);
        gate.Release.SetResult();
        await HarnessOf(provider).WaitUntilIdleAsync(CT);
    }

    [Fact]
    public async Task ToString_Should_ShowTheRecording_When_TheHostWasDisposed()
    {
        // arrange
        var provider = await StartAsync(static _ => { });
        var harness = HarnessOf(provider);
        await PublishAsync(provider, new OrderPlaced("A1"));
        await provider.DisposeAsync();

        // act
        var text = harness.ToString();

        // assert
        Assert.Equal("HarnessTextTests.OrderPlaced  published\n  {\"OrderId\":\"A1\"}", text);
    }

    [Fact]
    public async Task ToString_Should_ShowEveryMessageOnce_When_TheyShareAMessageId()
    {
        // arrange
        await using var provider = await StartAsync(
            bus =>
            {
                bus.UseDispatch(
                    new DispatchMiddlewareConfiguration(
                        static (_, next) => context =>
                        {
                            context.MessageId = "fixed";
                            return next(context);
                        },
                        "Ids"),
                    before: "Instrumentation");
                bus.AddEventHandler<OrderPlacedHandler>();
            });
        await PublishAsync(provider, new OrderPlaced("A1"));
        await HarnessOf(provider).WaitUntilIdleAsync(CT);

        // act
        var text = HarnessOf(provider).ToString();

        // assert
        Assert.Equal(
            "HarnessTextTests.OrderPlaced  published\n"
            + "  {\"OrderId\":\"A1\"}\n"
            + "└─ OrderPlacedHandler  consumed, attempt 1\n"
            + "   └─ HarnessTextTests.OrderShipped  published\n"
            + "        {\"OrderId\":\"A1\"}",
            text);
    }

    // A batch that is full can wait for another batch past the time at which it was due.
    [Theory]
    [InlineData(600, "0.6")]
    [InlineData(-5000, "0.0")]
    public async Task Render_Should_SayWhenTheBatchIsDue_When_ADeliveryCollects(
        int untilDue,
        string seconds)
    {
        // arrange
        await using var provider = await StartAsync(
            bus => bus.AddEventHandler<OrderPlacedHandler>());
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        var now = new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);
        var received = new HarnessEvent
        {
            Stage = HarnessStage.ReceiveStarted,
            Work = new object(),
            MessageId = "m1",
            Envelope = new MessageEnvelope { MessageId = "m1", MessageType = "order-placed" },
            Source = "memory:///q/orders",
            DeliveryId = "d1"
        };
        var tree = new HarnessTree();
        tree.Observe(received);
        tree.Observe(
            received with
            {
                Stage = HarnessStage.Delivery,
                Delivery = MessageDeliveryKind.BatchWaiting,
                Consumer = runtime.Consumers.Single(c => c.Name == nameof(OrderPlacedHandler)),
                DueTime = now.AddMilliseconds(untilDue)
            });

        // act
        var text = HarnessTree.Render(
            [new(tree, Name: null, [new(PendingWorkKind.Receive, received)], [])],
            now);

        // assert
        Assert.Equal(
            "  order-placed  sent outside a handler\n"
            + $"  └─ OrderPlacedHandler  collecting a batch, due in {seconds} s",
            text);
    }

    private static async Task<ServiceProvider> StartAsync(
        Action<IMessageBusHostBuilder> configure)

    {
        var bus = new ServiceCollection().AddMessageBusTestHarness().AddMessageBus();
        configure(bus);
        bus.AddInMemory();

        var provider = bus.Services.BuildServiceProvider();
        await HarnessOf(provider).StartAsync(CT);
        return provider;
    }

    private static MessageBusTestHarness HarnessOf(IServiceProvider provider)
        => provider.GetRequiredService<MessageBusTestHarness>();

    private static async Task PublishAsync(IServiceProvider provider, OrderPlaced message)
    {
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IMessageBus>().PublishAsync(message, CT);
    }

    public sealed record OrderPlaced(string OrderId);

    public sealed record OrderShipped(string OrderId);

    public sealed record ShipOrder(string OrderId);

    public sealed record ChargeCard(string OrderId) : IEventRequest<CardCharged>;

    public sealed record CardCharged(string OrderId);

    public sealed class InvoiceHandler(Script script) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            script.Run();
            return default;
        }
    }

    public sealed class OrderPlacedHandler(IMessageBus bus) : IEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
            => await bus.PublishAsync(new OrderShipped(message.OrderId), cancellationToken);
    }

    public sealed class ShippingBeforeInvoiceHandler(IMessageBus bus, Script script)
        : IEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            await bus.PublishAsync(new OrderShipped(message.OrderId), cancellationToken);
            script.Run();
        }
    }

    public sealed class ChargingHandler(IMessageBus bus) : IEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
            => await bus.RequestAsync(new ChargeCard(message.OrderId), cancellationToken);
    }

    public sealed class ChargeCardHandler : IEventRequestHandler<ChargeCard, CardCharged>
    {
        public ValueTask<CardCharged> HandleAsync(
            ChargeCard request,
            CancellationToken cancellationToken)
            => new(new CardCharged(request.OrderId));
    }

    public sealed class ShipOrderHandler : IEventRequestHandler<ShipOrder>
    {
        public ValueTask HandleAsync(ShipOrder request, CancellationToken cancellationToken)
            => default;
    }

    /// <summary>
    /// Fails the call with one number, counted across messages and attempts.
    /// </summary>
    public sealed class Script
    {
        private int _calls;

        public int FailingCall { get; init; }

        public void Run()
        {
            if (Interlocked.Increment(ref _calls) == FailingCall)
            {
                throw new InvalidOperationException("No address.");
            }
        }
    }

    public sealed class ScriptedHandler(Script script) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            script.Run();
            return default;
        }
    }

    public sealed class SeveralLinesHandler : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
            => throw new InvalidOperationException("No address.\r\nNo name.");
    }

    public sealed class UnreadableException : Exception
    {
        public override string Message => throw new NotSupportedException();
    }

    public sealed class UnreadableFailureHandler : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
            => throw new UnreadableException();
    }

    public sealed class Gate
    {
        public TaskCompletionSource Reached { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class ShipsThenWaitsHandler(IMessageBus bus, Gate gate)
        : IEventHandler<OrderPlaced>
    {
        public async ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            await bus.PublishAsync(new OrderShipped(message.OrderId), cancellationToken);
            gate.Reached.SetResult();
            await gate.Release.Task.WaitAsync(cancellationToken);
        }
    }

    public sealed class ShippingSagaState : SagaStateBase;

    public sealed class ShippingSaga : Saga<ShippingSagaState>
    {
        protected override void Configure(ISagaDescriptor<ShippingSagaState> descriptor)
        {
            descriptor.Timeout(TimeSpan.FromHours(1));
            descriptor
                .Initially()
                .OnEvent<OrderPlaced>()
                .StateFactory(static _ => new ShippingSagaState())
                .TransitionTo("Waiting");
            descriptor.During("Waiting").OnTimeout().TransitionTo("TimedOut");
            descriptor.Finally("TimedOut");
        }
    }
}
