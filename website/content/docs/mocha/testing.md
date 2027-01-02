---
title: "Testing"
description: "Test handlers, drive saga transitions and run message flows to completion on an in-memory bus with Mocha.Testing."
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

`Publications<T>()`, `Sends<T>()`, `Requests<T>()`, `Replies<T>()`, `ScheduledSends<T>()` and `ScheduledPublications<T>()` pair each payload with its options. Use `AddTestMessageBus()` to register a recording bus in a fresh service collection. Register `Acknowledge<T>()` for a request without a payload response. Requests with missing or null responses fail. A responder matches the exact request type. For an `IConsumer<T>`, `ConsumerTester.ExecuteAsync<TConsumer, TMessage>` runs one scoped consumer with the supplied `MessageInput` and returns the recording bus.

# Test a saga

Use the refund saga from [Sagas](./sagas.md). `ExecuteAsync` delivers a message to the current saga instance, infers its kind and throws when the step fails. The `Expect` methods check the most recent step.

```csharp
await using var saga = SagaTester.Create(new QuickRefundSaga());
var request = new RequestQuickRefundRequest
{
    OrderId = Guid.NewGuid(),
    Amount = 49.99m,
    CustomerId = "CUST-001",
    Reason = "Item not as described"
};

await saga.ExecuteAsync(request, ct);
saga.ExpectState("AwaitingRefund");
var command = saga.ExpectSentMessage<ProcessRefundCommand>();

await saga.ExecuteAsync(new ProcessRefundResponse
{
    OrderId = command.OrderId,
    Amount = command.Amount,
    RefundId = Guid.NewGuid(),
    Success = true,
    ProcessedAt = DateTimeOffset.UtcNow
}, ct);
saga.ExpectCompleted();
Assert.True(saga.ExpectReplyMessage<QuickRefundResponse>().Success);
```

To control metadata, use `DeliverAsync` with a `MessageInput`. It returns the step instead of throwing: the previous state, resulting state, outcome, error and the calls made during that step. `ReplyToAsync` delivers a reply to a recorded send with its saga headers and reply address, so parallel commands can be answered in either order. `FaultAsync` delivers a negative acknowledgement for a recorded send, as a failed peer would. Call `RequireSuccess()` on a step to throw its error, or `RequireHandled()` to also fail when the saga neither saved nor removed its state.

```csharp
var input = new MessageInput
{
    Kind = MessageKind.Request,
    CorrelationId = "refund-42",
    ResponseAddress = new Uri("queue://test/replies")
};

await using var refund = SagaTester.Create(new QuickRefundSaga());
var started = await refund.DeliverAsync(request, input, ct);
var send = Assert.Single(started.Sends<ProcessRefundCommand>());
var finished = await refund.ReplyToAsync(send, new ProcessRefundResponse
{
    OrderId = request.OrderId,
    Amount = request.Amount,
    RefundId = Guid.NewGuid(),
    Success = true,
    ProcessedAt = DateTimeOffset.UtcNow
}, ct);

Assert.True(finished.Removed);
var reply = Assert.Single(finished.Replies<QuickRefundResponse>());
Assert.Equal(input.CorrelationId, reply.Options.CorrelationId);
```

To test a timeout, pass a `FakeTimeProvider` to `SagaTester.Create`. Advance it, call `TakeDueMessages()` and pass each returned message to `DeliverAsync`. Cancelled schedules are excluded. The tester exercises one saga instance. Use a real bus and store for competing deliveries.

# Run a message flow

`InMemoryTestHost` starts a fresh in-memory bus with message tracking and in-memory saga storage. `RunAsync` runs an action and returns when every message it caused has been handled.

```csharp
await using var host = await InMemoryTestHost.StartAsync(
    b => b.AddEventHandler<OrderPlacedHandler>().AddEventHandler<ShippingHandler>(),
    ct);

var run = await host.RunAsync(bus => bus.PublishAsync(new OrderPlaced(42), ct), ct);

run.ShouldHaveConsumed<OrderPlaced, OrderPlacedHandler>();
run.ShouldHaveSent<ShipOrder>(m => m.OrderId == 42);
```

A run completes when no message is in a dispatch, handed to a transport, queued, being received, in a consumer, staged in an outbox without a reported outcome or committed but not yet relayed. A message scheduled for a later time does not keep the run open. It is listed in `run.Scheduled`.

A positive assertion without a count expects exactly one match and returns it. Pass a count first to expect exactly that many: `run.ShouldHaveConsumed<OrderPlaced>(2)` returns both. The failure states how many matched. `ShouldNotHavePublished`, `ShouldNotHaveSent`, `ShouldNotHaveDispatched`, `ShouldNotHaveConsumed`, `ShouldHaveNoFailures` and `ShouldHaveNoMessages` exist on a run only. A session snapshot is a position in a stream, so assert on its views instead, for example `Assert.Empty(snapshot.Published<OrderPlaced>())`.

The first failure ends the run with an exception that contains the failing consumer, the error and the message timeline. Retries are not awaited. Set `AllowFailures` to let the run continue through retries and assert on `run.Failed` instead. A redelivery scheduled for a later time is listed in `run.Scheduled`. A run that does not complete within 30 seconds fails with the work still in flight. The deadline is disabled while a debugger is attached.

```csharp
var run = await host.RunAsync(
    bus => bus.PublishAsync(new OrderPlaced(43), ct),
    new TestRunOptions { AllowFailures = true },
    ct);

Assert.Single(run.Failed);
```

| `TestRunOptions`     | Effect                                                                                                                                                                                               |
| -------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `Timeout`            | Overrides the 30 second deadline.                                                                                                                                                                    |
| `AllowFailures`      | Waits through failures and returns them in `run.Failed`.                                                                                                                                             |
| `WaitForOutboxRelay` | When `false`, the run ends at the outbox commit. Use it only on a host whose relay does not run. A relay that sends the message later is work outside a run.                                         |
| `Attribution`        | `Exclusive` (default) holds everything the tracker records while the run is open. `Causal` holds what the action caused and lets runs overlap.                                                       |
| `ExternalQueues`     | Names of queues that another system consumes. A message queued there is not waited for. A message on any other queue that no tracked host consumes fails the run at once, also with `AllowFailures`. |
| `Include`            | For a causal run, adds dispatches that did not start in the action.                                                                                                                                  |
| `TimeProvider`       | Decides when a scheduled message is due. `InMemoryTestHost` uses the host's `TimeProvider`.                                                                                                          |

## Isolation

Each `InMemoryTestHost` has its own service provider, transport and tracker. A run is exclusive by default: it holds everything the tracker records while it is open, and one exclusive run can be open on a tracker at a time. A second run is refused, and so is a run that starts while work from an earlier failed run is still executing. Work recorded while no run is open fails the next run, which lists it, because no run waited for it or checked its failures. Call `ShouldHaveNoWorkOutsideRuns()` on the host or the tracker at the end of a test to check for it explicitly. Disposing the host only stops it.

Set `Attribution = RunAttribution.Causal` for runs that overlap on one tracker. A causal run holds the messages its action dispatched and everything they caused, and follows them through the execution context of its action.

`run.Timeline` holds the run's events in order. `run.Dispatched`, `run.Consumed`, `run.Failed`, `run.Scheduled` and `run.Unrouted` group them. `ToDiagnosticString()` formats the timeline without payloads or header values.

## Advance time

Register a `FakeTimeProvider` as the bus `TimeProvider` to schedule messages. `ContinueAsync` runs another action in the same run and waits for the scheduled messages that it releases.

```csharp
var time = new FakeTimeProvider();
await using var host = await InMemoryTestHost.StartAsync(
    b =>
    {
        b.Services.AddSingleton<TimeProvider>(time);
        b.AddEventHandler<ReminderHandler>();
    },
    ct);

var run = await host.RunAsync(
    async bus => await bus.SchedulePublishAsync(new Reminder(7), time.GetUtcNow().AddHours(1), ct),
    ct);
run.ShouldHaveScheduled<Reminder>();

run = await run.ContinueAsync(() =>
{
    time.Advance(TimeSpan.FromHours(1));
    return ValueTask.CompletedTask;
}, ct);
run.ShouldHaveConsumed<Reminder>();
```

The PostgreSQL transport keeps a scheduled message in its queues and delivers it when the database clock says it is due. A run lists it in `run.Scheduled` until then and waits for it once it is due. A `FakeTimeProvider` does not make the database deliver it.

## Test an ASP.NET Core application

An exclusive run holds everything the application's bus records while the run is open, so the action can send an HTTP request to a `TestServer`.

```csharp
builder.Services.AddMessageBus().AddInMemory().AddMessageTracking(tracker);
builder.WebHost.UseTestServer();

var run = await tracker.RunAsync(
    async () => (await client.PostAsync("/orders/8", null, ct)).EnsureSuccessStatusCode(),
    ct);
```

A causal run follows messages through the execution context of its action. Set `PreserveExecutionContext` on the `TestServer` for it, or select the root messages with `Include`, for example `Include = m => m.Message is OrderAccepted { Id: 8 }`.

## Use a broker

The in-memory and PostgreSQL transports report when a message is queued and acknowledged, so a run over them completes when every queue it used is empty. Register the same tracker on every host that shares the database and give each a name.

```csharp
var tracker = new MessageTracker();
orders.AddMessageTracking(tracker, "orders");
shipping.AddMessageTracking(tracker, "shipping");

var run = await tracker.RunAsync(() => bus.PublishAsync(new OrderPlaced(42), ct), ct);

run.ShouldHaveConsumed<OrderPlaced>();
```

RabbitMQ and Azure Service Bus do not report queue deliveries, so a run cannot tell when their queues are empty. A run that sends over such a transport fails at once with an exception that says so. Open a session with `tracker.BeginSession()` before the action and wait for the expected outcome, as the next section describes.

# Wait for an observation

A session waits for a single observation without completion tracking. Open it with `tracker.BeginSession()` before the action. Each wait examines events since the session started and uses the deadline of a run by default: 30 seconds, unlimited while a debugger is attached.

| Condition                            | Evidence                                                                                                                   |
| ------------------------------------ | -------------------------------------------------------------------------------------------------------------------------- |
| `WaitForPublishedAsync<T>`           | A logical dispatch succeeded, possibly by staging an outbox entry.                                                         |
| `WaitForDeliveryAsync(kind)`         | The provider reported a decision such as `OutboxCommitted` or `TransportSent`.                                             |
| `WaitForHandledAsync<T, TConsumer>`  | The terminal handler returned.                                                                                             |
| `WaitForConsumedAsync<T, TConsumer>` | The handler ran and the consumer pipeline finished successfully. The wait fails when the consumer gives up on the message. |
| `WaitForFailedAsync<T>`              | An attempt failed. A retry can still succeed.                                                                              |

Use `WaitForCountAsync` for multiple matches. `ShouldObserveNoneDuringAsync` fails when a matching event exists or arrives during a time window, and `WaitForQuietPeriodAsync` waits for an interval without events. Both are timed checks: a slow broker can still deliver later. A failed wait or assertion throws `MessageTrackingException`. `Snapshot()` freezes the observed timeline. Use `ForConversation(id)` to follow related messages. The tracker retains 8,192 events by default. Use `new MessageTracker(capacity: 16384)` to increase the limit. An expired checkpoint throws.

# Substitute an external peer

`AddTestEventHandler<T>(handler)` registers a delegate as an independent subscriber, and `AddTestRequestHandler<TRequest, TResponse>(handler)` registers a responder that uses the normal reply and fault paths. Supply `name` to set the consumer name. Without a name the consumer is named after the message type and the order of registration, for example `TestOrderPlacedEventHandler1`.

# Test durable messaging

Use the real bus and provider. Start only `MessagingWorkers.Runtime` to pause outbox forwarding on a fresh test provider. Check committed business rows and outbox data from a second context. With the EF Core PostgreSQL outbox, `context.ReadOutboxMessagesAsync(ct)` returns the persisted messages in the order they were written, each with its envelope (message type, destination, headers and body), attempt count and transaction ID. It reads in the transaction of the context, and it does not return a message the relay has dispatched, because the relay deletes that row. Decode a payload with `runtime.DeserializeMessage(message.Envelope)`. Repeat with a rollback. The views say what was proven. `Dispatched`, `Published<T>()`, `Sent<T>()` and `Scheduled<T>()` list messages whose dispatch completed and that no outbox rolled back. `Staged<T>()` lists messages in an outbox without a reported outcome, `Committed<T>()` those whose commit the outbox reported, `RolledBack<T>()` those it reported as not written, and `ReachedTransport<T>()` those a transport finished sending. When the outbox cannot tell whether a message was written, for example after a rollback to a savepoint followed by a commit, it reports `OutboxOutcomeUnknown`. A run does not wait for such a message, and the outbox views and the assertions built on them throw for it with a text that says so. Read the database instead, or use `ReachedTransport<T>()` or `Consumed<T>()`. On PostgreSQL, RabbitMQ and Azure Service Bus, `Acknowledged` records a successful settlement call. Check `Released`, `SettlementSkipped` and `SettlementFailed` separately.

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
