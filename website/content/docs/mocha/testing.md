---
title: "Testing"
description: "Test handlers, drive saga transitions and track delivery across Mocha buses with Mocha.Testing."
---

Install the test helpers in a test project. The examples use xUnit assertions and `ct` for the test cancellation token.

```bash
dotnet add package Mocha.Testing
```

```csharp
using Mocha;
using Mocha.Testing;
```

# Test a handler or service

Pass a `TestMessageBus` to code that uses `IMessageBus`. All calls are recorded in order. No transport or database is started.

```csharp
var bus = new TestMessageBus()
    .Respond<CheckStock, StockResult>(q => new StockResult(q.ProductId, true));

await new OrderService(bus).PlaceOrderAsync(order, ct);

var check = Assert.Single(bus.Requests<CheckStock>());
Assert.Equal(order.ProductId, check.Message.ProductId);
bus.ShouldHavePublished<OrderPlaced>(m => m.OrderId == order.Id);
```

Use `AddTestMessageBus()` to register a recording bus in a fresh service collection. Register `Acknowledge<T>()` for a request without a payload response. Requests with missing or null responses fail. For an `IConsumer<T>`, `ConsumerTester.ExecuteAsync<TConsumer, TMessage>` runs one scoped consumer with the supplied `MessageInput` and returns the recording bus.

# Test a saga

Use the refund saga from [Sagas](./sagas.md). Deliver the request with its original metadata. Each step returns the previous state, resulting state, outcome, error and the calls made during that step.

```csharp
await using var saga = SagaTester.Create(new QuickRefundSaga());
var request = new RequestQuickRefundRequest
{
    OrderId = Guid.NewGuid(),
    Amount = 49.99m,
    CustomerId = "CUST-001",
    Reason = "Item not as described"
};
var input = new MessageInput
{
    Kind = MessageKind.Request,
    CorrelationId = "refund-42",
    ResponseAddress = new Uri("queue://test/replies")
};

var started = await saga.DeliverAsync(request, input, ct);
var command = Assert.Single(started.Sends<ProcessRefundCommand>());
var finished = await saga.ReplyToAsync(command, new ProcessRefundResponse
{
    OrderId = request.OrderId,
    Amount = request.Amount,
    RefundId = Guid.NewGuid(),
    Success = true,
    ProcessedAt = DateTimeOffset.UtcNow
}, ct);

Assert.Equal("AwaitingRefund", started.State?.State);
Assert.True(finished.Removed);
var reply = Assert.Single(finished.Replies<QuickRefundResponse>());
Assert.Equal(input.CorrelationId, reply.Options.CorrelationId);
Assert.True(reply.Message.Success);
```

`ReplyToAsync` correlates a reply with the selected send. When a saga issues parallel commands, reply in either order. To test bad metadata or late events, pass the actual headers to `DeliverAsync`. The convenience methods `ExecuteAsync` and `Plan().On(...)` automatically correlate follow-ups to the current saga instance.

To test a timeout, pass a `SagaTestClock` to `SagaTester.Create`. Call `AdvanceTime` to obtain due messages in order, then `DeliverAsync` with the selected operation. Cancelled schedules are excluded. The isolated runner exercises one saga instance. Use a real bus and store for competing deliveries.

# Observe a running bus

`MessageBusFixture.StartAsync` creates a fresh in-memory bus with passive tracking. The tracker registers a diagnostic listener and creates no subscriptions.

```csharp
await using var fixture = await MessageBusFixture.StartAsync(
    b => b.AddEventHandler<OrderPlacedHandler>(), ct);

await using var run = fixture.Tracker.BeginSession();
await fixture.Bus.PublishAsync(new OrderPlaced(42), ct);
await run.WaitForConsumedAsync<OrderPlaced, OrderPlacedHandler>(
    e => e.OrderId == 42, cancellationToken: ct);

var result = run.Snapshot();
result.ShouldHavePublished<OrderPlaced>();
result.ShouldHaveNoFailures();
```

For an existing application, register `AddMessageTracking("orders")` on its bus builder before building the provider. Resolve `MessageTracker` from the provider. For multiple services, pass the same tracker instance and a different host name to each builder.

```csharp
var tracker = new MessageTracker();
orders.AddMessageTracking(tracker, "orders");
shipping.AddMessageTracking(tracker, "shipping");
```

Start the receiving service before publishing. Open a session before the action, including an HTTP request. Filter by a unique business key or conversation to isolate concurrent tests. The tracker retains 8,192 events by default. Use `new MessageTracker(capacity: 16384)` to increase the limit. An expired checkpoint throws.

## Choose a stopping point

| Condition | Evidence |
| --- | --- |
| `WaitForPublishedAsync<T>` | A logical dispatch succeeded, possibly by staging an outbox entry. |
| `WaitForDeliveryAsync(kind)` | The provider reported a decision such as `OutboxCommitted` or `TransportSent`. |
| `WaitForHandledAsync<T, TConsumer>` | The terminal handler returned. |
| `WaitForConsumedAsync<T, TConsumer>` | The handler ran and the consumer pipeline finished successfully. |
| `WaitForFailedAsync<T>` | An attempt failed. A retry can still succeed. |

Each wait examines events since session start and waits up to ten seconds by default. Waiting for one subscriber leaves other subscribers independent. Use `WaitForCountAsync` for multiple matches and `AssertNoneAsync` for a negative observation window. `WaitForInactivityAsync` measures a quiet interval. It cannot prove all broker and outbox work has finished.

`Snapshot()` freezes the observed timeline. It retains both failed and successful attempts, including immediate and delayed retry counts. `ShouldHaveNoFailures()` rejects recovered failures. Use `ForConversation(id)` to follow related messages and `ToDiagnosticString()` to inspect the timeline without header values or payloads.

## Test durable messaging

Use the real bus and provider. Start only `MessagingWorkers.Runtime` to pause outbox forwarding on a fresh test provider. Check committed business rows and outbox data from a second context. Decode stored envelopes with `runtime.DeserializeMessage(envelope)`. Repeat with a rollback. For delivery, run the worker and wait for the destination consumer separately. On PostgreSQL, RabbitMQ and Azure Service Bus, `Acknowledged` records a successful settlement call. Check `Released`, `SettlementSkipped` and `SettlementFailed` separately.

# Snapshot a workflow

Install `CookieCrumble.Mocha` and the CookieCrumble adapter for your test framework. With the CookieCrumble generator enabled the module is discovered automatically.

```csharp
using CookieCrumble;
using CookieCrumble.Mocha;

Snapshot.Create()
    .AddSagaHistory(saga.History, "Refund steps")
    .MatchMarkdown();
```

Use `AddTimeline` for events in observed order. Snapshot the tracking result directly for a grouped summary. Snapshots normalize message IDs and omit timing, payloads and headers. Assert business fields separately.
