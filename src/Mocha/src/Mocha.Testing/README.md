# Mocha.Testing

Use the same message contracts, consumers, serializers and saga definitions as your application.
The package supports any .NET test framework. The examples use xUnit and `ct` for the test
cancellation token.

```sh
dotnet add package Mocha.Testing
```

```csharp
using Microsoft.Extensions.DependencyInjection;
using Mocha;
using Mocha.Testing;
using Mocha.Transport.InMemory;
```

| Test question | API |
| --- | --- |
| What calls did my service make? | `TestMessageBus` |
| How does a scoped `IConsumer<T>` use its context? | `ConsumerTester.ExecuteAsync` |
| What changed during one saga step? | `SagaTester.Create` |
| Did a specific application consumer finish? | `MessageTracker` on a real bus |
| What did an independent subscriber receive? | `SubscribeProbe<T>` |
| Did a database write commit or a worker forward an envelope? | Provider delivery events and a fresh database context |

## Record the calls a service makes

```csharp
var bus = new TestMessageBus()
    .Respond<FindStock, Stock>(q => new Stock(q.ProductId, Available: true))
    .Acknowledge<Reserve>();

await new OrderService(bus).PlaceOrderAsync(order, ct);

var placed = bus.ShouldHavePublished<OrderPlaced>(o => o.OrderId == order.Id);
var request = Assert.Single(bus.Requests<FindStock>());
Assert.Null(request.Options.ScheduledTime);
```

`RespondAsync<TRequest, TResponse>` takes a callback returning `ValueTask<TResponse>`.
Unconfigured requests, missing acknowledgements and null responses fail. The last response
registered for the exact request and response types wins. A callback can throw, fault its
task or observe cancellation.

`Messages` returns operations in call order. `Publications<T>()`, `Sends<T>()`, `Requests<T>()`,
`Replies<T>()`, `ScheduledSends<T>()` and `ScheduledPublications<T>()` pair a typed payload
with its options and original `Record`. `Published`, `Sent`, `Requested` and `Replied` return payloads.
Each snapshot holds payloads by reference and a shallow copy of the original header dictionary.

Explicit schedules have a token. A successful cancellation marks `IsCancelled` in subsequent
snapshots. `ScheduledTime` also reads delays on regular publishes and sends. The recorder
never delivers schedules automatically. `Clear()` preserves response configuration.

Use `services.AddTestMessageBus()` after any application registrations in a fresh service
collection. This replaces the unkeyed `IMessageBus`. Existing workers stay registered.
For a real EF outbox test keep the actual bus registered.

## Deliver to a scoped consumer

```csharp
var calls = await ConsumerTester.ExecuteAsync<ShippingHandler, ShipOrder>(
    new ShipOrder(42),
    new MessageInput { Headers = new Dictionary<string, object?> { ["tenant"] = "store" } },
    services => services.AddScoped<IInventory, InMemoryInventory>(),
    ct);

calls.ShouldHavePublished<OrderShipped>();
```

The fixture runs the actual consumer pipeline on an already parsed message without transport
workers. A real host is required to exercise broker routing and wire serialization.

## Drive a saga one message at a time

```csharp
var clock = new SagaTestClock(DateTimeOffset.UnixEpoch);
await using var saga = SagaTester.Create(new CheckoutSaga(), clock);
var input = new MessageInput
{
    Kind = MessageKind.Request,
    CorrelationId = "checkout-11",
    ResponseAddress = new Uri("queue://test/replies")
};

var started = await saga.DeliverAsync(new Checkout(11), input, ct);
var reserve = Assert.Single(started.Sends<Reserve>());
var finished = await saga.ReplyToAsync(reserve, new Reserved(), ct);

Assert.Equal("Pending", started.State?.State);
Assert.True(finished.Removed);
finished.ShouldHavePublished<Accepted>();
finished.ShouldHaveReplied<Receipt>(r => r.Succeeded);
```

`DeliverAsync` evaluates the route with the supplied message kind, headers and optional
destination. It supplies no implicit saga identifier. `ReplyToAsync` takes the recorded send,
including its reply or fault address and saga headers. The runner handles a single saga
instance. For competing instances and concurrent delivery use a configured bus and store.

Each step exposes detached `PreviousState` and `State` snapshots, `Outcome`, `Error` and
the calls from that step. A saved or removed state describes the saga store transaction.
Subsequent dispatch or an outer EF transaction can still fail. Inspect `History` for earlier
steps and `Bus.Messages` for all operations. Supply dependencies with `configureServices`.

`AdvanceTime` releases due operations in schedule order. Pass a returned operation to
`DeliverAsync` to deliver it to this saga. Cancelled operations stay excluded. When using
an external `TimeProvider`, advance it directly and call `TakeDueMessages()`. The built-in
`SagaTestClock` controls UTC scheduling time. System timers and external clocks run independently.

For transition tests, `ExecuteAsync` and `Plan().On(...)` infer the kind and correlate follow-ups
to the active instance. They throw on failure. `SetState` or `WithState` seeds an existing instance.

```csharp
await SagaTester.Create(new CheckoutSaga())
    .Plan()
    .On(new Checkout(11))
    .ExpectState("Pending")
    .ExpectSendMessage<Reserve>((s, m) => Assert.Equal(s.OrderId, m.OrderId))
    .On(new Reserved())
    .ExpectPublishedMessage<Accepted>()
    .ExpectCompletion()
    .RunAll(ct);
```

## Observe an actual bus

```csharp
await using var fixture = await MessageBusFixture.StartAsync(
    b => b.AddEventHandler<FulfillmentHandler>(), ct);

var result = await fixture.Tracker.TrackAsync(
    () => fixture.Bus.PublishAsync(new OrderPlaced(42), ct),
    session => session.WaitForConsumedAsync<OrderPlaced, FulfillmentHandler>(
        o => o.OrderId == 42, cancellationToken: ct),
    ct);

result.ShouldHavePublished<OrderPlaced>();
result.ShouldHaveConsumed<OrderPlaced, FulfillmentHandler>();
result.ShouldHaveNoFailures();
```

The fixture owns one in-memory provider, scope and worker lifecycle. Tracking adds no routes
and keeps the application clock unchanged. For an existing test host register
`builder.AddMessageTracking("orders")` before building it and resolve `MessageTracker` from DI.

For two services sharing a broker, register the same tracker on both host builders.
Start the receiving service before publishing. Open the session before triggering the action,
including HTTP requests and background jobs.

```csharp
var tracker = new MessageTracker();
orders.AddMessageTracking(tracker, "orders");
shipping.AddMessageTracking(tracker, "shipping");

// After starting both hosts
await using var run = tracker.BeginSession(timeout: TimeSpan.FromSeconds(15));
await client.PostAsJsonAsync("/orders", order, ct);
await run.WaitForConsumedAsync<ShipOrder, ShippingHandler>(
    m => m.OrderId == order.Id, host: "shipping", cancellationToken: ct);
var sent = Assert.Single(run.Snapshot().Sent<ShipOrder>());
var trace = run.Snapshot().ForConversation(sent.ConversationId!);
```

A session includes events after its starting position. Concurrent waits and checkpoints are
independent. Use a unique business key, `BeginSession(filter: ...)` or a conversation ID to
separate simultaneous tests sharing a provider. `CreateCheckpoint()` and `Since(checkpoint)`
support repeated snapshots of the same interval. The default tracker retains 8,192 events.
Reading past retained history fails explicitly. Configure `capacity` for larger scenarios.

- `WaitForHandledAsync<T, TConsumer>` observes the terminal handler returning.
- `WaitForConsumedAsync<T, TConsumer>` waits for a successful closed consumer pipeline that
  invoked the handler. `WaitForConsumeAsync<T, TConsumer>` also returns failed or skipped attempts.
- `WaitForFailedAsync<T>` and `Failed<T>()` include failures followed by successful retries.
  `ShouldHaveNoFailures()` rejects recovered failures too. Inspect the immediate and delayed
  retry counts, `AttemptId`, `BatchId`, `Saga` and `Error` for precise assertions.
- `WaitForCountAsync` waits for a minimum count matching a timeline predicate. A snapshot
  assertion checks only events already observed. `AssertNoneAsync` also observes a time window.
  `WaitForInactivityAsync` checks a quiet interval. A slow broker can still deliver later.
- Waits use a ten-second default monotonic deadline. A timeout or failed assertion includes
  recent observations with consumer names and exception types. Inspect `ToDiagnosticString()`
  for the full timeline. Payloads and header values are omitted from the formatted diagnostics.

## Substitute an external peer

```csharp
var services = new ServiceCollection();
var builder = services.AddMessageBus().AddInMemory()
    .AddRequestHandler<FindStock, Stock>(q => new Stock(q.ProductId, Available: true));
var subscriber = builder.SubscribeProbe<OrderPlaced>();

await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var running = await provider.StartMessageBusAsync(ct);
await using var scope = provider.CreateAsyncScope();
var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
var stock = await bus.RequestAsync(new FindStock(42), ct);
await bus.PublishAsync(new OrderPlaced(42), ct);
var placed = await subscriber.WaitAsync(o => o.OrderId == 42, cancellationToken: ct);
```

Delegate request handlers use the normal command, reply and fault paths. Register a single
responder for a request contract on an isolated test bus. Event callbacks run sequentially
in registration order and asynchronous callbacks are awaited. Supply `name` to override
the generated consumer name. `SubscribeProbe<T>` (also available as `Observe<T>`) adds a real
subscriber. Each wait independently searches the full history, including prior deliveries.

## Verify durable effects

`StartMessageBusAsync(ct)` starts all registered messaging services in order. Its handle stops
them in reverse order. A running application host already owns this lifecycle. For a stopped
outbox test use `StartMessageBusAsync(MessagingWorkers.Runtime, ct)` on a fresh provider.
Use `MessageEnvelopeReader.Parse` and `runtime.DeserializeMessage(envelope)` to decode stored
bytes using the configured serializer and message identity or a registered enclosed type.

`WaitForPublishedAsync<T>` proves logical dispatch. Check `WaitForDeliveryAsync` for provider
events such as `OutboxStaged`, `OutboxCommitted`, `OutboxRolledBack`, `Scheduled`,
`ScheduleReleased`, `TransportSent` or `InboxDuplicate`. Match the message or transaction IDs.
An outbox commit requires a provider that observes the transaction. Verify the business row
and committed outbox record from a second context. A successful transport send only means the
transport returned successfully. Await the receiving handler separately. On PostgreSQL,
RabbitMQ and Azure Service Bus, `Acknowledged` or `Released` records a successful transport
settlement call. A skipped or failed settlement has its own event.

## Optional snapshots

Install `CookieCrumble.Mocha` and the CookieCrumble adapter for your test framework.
Use `saga.History.MatchInlineSnapshot(...)` or `run.Snapshot().MatchMarkdownSnapshot()`.
Snapshots normalize message IDs and omit payloads, headers and timing. Snapshot a timeline
only when its observed ordering is relevant.
