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
| What did a message cause, once everything has been handled? | `InMemoryTestHost.RunAsync` |
| What did a message cause across hosts on PostgreSQL? | `MessageTracker.RunAsync` |
| Did a specific observation happen on a broker? | A session from `MessageTracker.BeginSession` |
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
Unconfigured requests, missing acknowledgements and null responses fail. A responder matches
the exact request type. The last response registered for a request and response type wins.

`Messages` returns operations in call order. `Publications<T>()`, `Sends<T>()`, `Requests<T>()`,
`Replies<T>()`, `ScheduledSends<T>()` and `ScheduledPublications<T>()` pair a typed payload
with its options and original `Record`. Each record holds the payload by reference and a
shallow copy of the header dictionary.

`ShouldHaveNoMessages()` checks that no operation of any kind was recorded: no publish, send,
request, reply or schedule. A schedule that was cancelled afterwards still counts. The failure
is a `MessageTrackingException` that lists the operation and message type of each call.
`Assert.Empty(bus.Publications<object>())` covers publishes only.

Explicit schedules have a token. A successful cancellation marks `IsCancelled` in subsequent
records. `ScheduledTime` also reads delays on regular publishes and sends. The recorder never
delivers schedules. `Clear()` preserves response configuration.

Use `services.AddTestMessageBus()` after any application registrations in a fresh service
collection. This replaces the unkeyed `IMessageBus`. For a real EF outbox test keep the actual
bus registered.

## Deliver to a scoped consumer

```csharp
var calls = await ConsumerTester.ExecuteAsync<ShippingHandler, ShipOrder>(
    new ShipOrder(42),
    new MessageInput { Headers = new Dictionary<string, object?> { ["tenant"] = "store" } },
    services => services.AddScoped<IInventory, InMemoryInventory>(),
    ct);

calls.ShouldHavePublished<OrderShipped>();
```

The tester runs the consumer pipeline on an already parsed message without transport workers.

## Drive a saga one message at a time

```csharp
await using var saga = SagaTester.Create(new CheckoutSaga());

await saga.ExecuteAsync(new Checkout(11), ct);
saga.ExpectState("Pending");
var reserve = saga.ExpectSentMessage<Reserve>();

await saga.ExecuteAsync(new Reserved(), ct);
saga.ExpectCompleted();
saga.ExpectPublishedMessage<Accepted>();
```

`ExecuteAsync` infers the message kind, correlates follow-ups to the active instance and throws
when the step fails. `ExpectState`, `ExpectSentMessage<T>`, `ExpectPublishedMessage<T>`,
`ExpectReplyMessage<T>` and `ExpectSendOptions` check the most recent step. `SetState` seeds
an existing instance.

```csharp
var input = new MessageInput
{
    Kind = MessageKind.Request,
    CorrelationId = "checkout-11",
    ResponseAddress = new Uri("queue://test/replies")
};

await using var checkout = SagaTester.Create(new CheckoutSaga());
var started = await checkout.DeliverAsync(new Checkout(11), input, ct);
var send = Assert.Single(started.Sends<Reserve>());
var faulted = await checkout.FaultAsync(send, new InvalidOperationException("out of stock"), ct);

Assert.Equal("Failed", faulted.RequireSuccess().StateName);
```

`DeliverAsync` evaluates the route with the supplied message kind, headers and optional
destination and supplies no implicit saga identifier. It reports failures on the returned step.
`ReplyToAsync` delivers a reply to a recorded send with its saga headers and reply address.
`FaultAsync` delivers the negative acknowledgement that the runtime sends when a handler
throws: the error code `Exception` and a text that names the exception type, not its message.
`RequireSuccess()` throws the error of a failed step. `RequireHandled()` also fails when the
saga neither saved nor removed its state, as for a reply that matched no instance. A failed
`Expect...` or `Require...` check throws `SagaAssertionException`.

Each step exposes detached `PreviousState` and `State` snapshots, `Outcome`, `Error` and the
calls from that step. Inspect `History` for earlier steps and `Bus.Messages` for all operations.
Supply dependencies with `configureServices`. The tester handles a single saga instance. For
competing instances and concurrent delivery use a configured bus and store.

To test a timeout, pass a `TimeProvider` such as `FakeTimeProvider` to `SagaTester.Create`.
Advance it and call `TakeDueMessages()` to receive due operations in schedule order. Pass each
one to `DeliverAsync`. Cancelled operations are excluded.

## Run a message flow

```csharp
await using var host = await InMemoryTestHost.StartAsync(
    b => b.AddEventHandler<FulfillmentHandler>(),
    ct);

var run = await host.RunAsync(bus => bus.PublishAsync(new OrderPlaced(42), ct), ct);

run.ShouldHaveConsumed<OrderPlaced, FulfillmentHandler>();
run.ShouldHaveNoFailures();
```

`InMemoryTestHost` owns one in-memory provider with message tracking and in-memory saga
storage. `RunAsync` runs the action in a new service scope and returns when the tracked hosts
have no work left. A run completes when no message is in a dispatch, handed to a transport,
queued, being received, in a consumer, staged in an outbox without a reported outcome or
committed but not yet relayed. A message scheduled for a later time does not keep the run
open and is listed in `run.Scheduled`.

- The first failure ends the run with a `MessageTrackingException` that names the consumer,
  the error and the timeline. `AllowFailures` lets the run continue through retries and
  returns the failures in `run.Failed`.
- A request in the action that is answered with a fault ends the run the same way. The
  `RemoteErrorException` is the inner exception. Catch it in the action to assert on the
  failure.
- A message queued where no receive endpoint of a tracked host consumes it ends the run at
  once with an exception that names the message and the queue, also with `AllowFailures`.
  List the queue name in `TestRunOptions.ExternalQueues` when another system consumes it. A
  message on such a queue is not waited for.
- A run fails after 30 seconds with a description of the work still in flight. Set `Timeout`
  to change the deadline. The deadline is disabled while a debugger is attached.
- `run.Timeline` holds the events of the run in order. `Dispatched`, `Consumed`, `Failed`,
  `Scheduled` and `Unrouted` group them. `Unrouted` lists messages that reached no queue.
- `ContinueAsync` runs another action in the same run, for example advancing a
  `FakeTimeProvider` registered as the bus `TimeProvider`, and waits for the released messages.
- The PostgreSQL transport keeps a scheduled message in its queues and delivers it when the
  database clock says it is due. A run lists it in `run.Scheduled` until then and waits for it
  once it is due. A `FakeTimeProvider` does not make the database deliver it.
- Work recorded while no run is open fails the next run, which lists it. Call
  `ShouldHaveNoWorkOutsideRuns()` on the host or the tracker at the end of a test to check for
  it explicitly. Disposing the host only stops it.

A positive assertion without a count expects exactly one match and returns it:
`run.ShouldHavePublished<OrderPlaced>()`. Pass a count first to expect exactly that many:
`run.ShouldHaveConsumed<OrderPlaced>(2)` returns both. The failure states how many matched.
`ShouldNotHavePublished`, `ShouldNotHaveSent`, `ShouldNotHaveDispatched`,
`ShouldNotHaveConsumed`, `ShouldHaveNoFailures` and `ShouldHaveNoMessages` exist on a run only.
A session snapshot is a position in a stream, so assert on its views instead, for example
`Assert.Empty(snapshot.Published<OrderPlaced>())`.

### Isolation

A run is exclusive by default: it holds everything the tracker records while it is open, so
it needs no execution context and also works through a `TestServer` or an out-of-process
caller. One exclusive run can be open on a tracker at a time. A second run is refused, and
so is a run that starts while work from an earlier failed run is still executing. Each
`InMemoryTestHost` has its own provider, transport and tracker, so tests on separate hosts
run in parallel.

Set `TestRunOptions.Attribution` to `RunAttribution.Causal` for runs that overlap on one
tracker. A causal run holds the messages its action dispatched and everything they caused. It
follows messages through the execution context of its action. Select other root messages
with `TestRunOptions.Include`.

### Other transports

`MessageTracker.RunAsync` runs an action on any bus registered with `AddMessageTracking`.
The in-memory and PostgreSQL transports report when a message is queued and acknowledged, so
a run over them completes when every queue it used is empty. Register the same tracker on
every host that shares the database and give each a name.

```csharp
var tracker = new MessageTracker();
orders.AddMessageTracking(tracker, "orders");
shipping.AddMessageTracking(tracker, "shipping");

var run = await tracker.RunAsync(() => bus.PublishAsync(new OrderPlaced(42), ct), ct);

run.ShouldHaveConsumed<OrderPlaced>();
```

RabbitMQ and Azure Service Bus do not report queue deliveries, so a run cannot tell when
their queues are empty. A run that sends over such a transport fails at once with an
exception that says so. Wait for the expected outcome with a session instead.

With an outbox, a run waits until the relay has handed each committed message to the
transport. Set `WaitForOutboxRelay = false` only on a host whose relay does not run. The run
then ends at the commit, and a relay that sends the message later is work outside a run.

## Wait for a single observation

```csharp
await using var session = tracker.BeginSession(timeout: TimeSpan.FromSeconds(15));
await client.PostAsJsonAsync("/orders", order, ct);
await session.WaitForConsumedAsync<ShipOrder, ShippingHandler>(
    m => m.OrderId == order.Id, host: "shipping", cancellationToken: ct);
var trace = session.Snapshot().ForConversation(conversationId);
```

A session includes events after its starting position. Each wait uses the deadline of a run
by default: 30 seconds, unlimited while a debugger is attached. Use a unique business key,
`BeginSession(filter: ...)` or a conversation ID to separate simultaneous tests sharing a
provider. The default tracker retains 8,192 events. Reading past retained history fails.
Configure `capacity` for larger scenarios.

- `WaitForHandledAsync<T, TConsumer>` observes the terminal handler returning.
- `WaitForConsumedAsync<T, TConsumer>` waits for a successful consumer pipeline and fails when
  the consumer gives up on the message. `WaitForConsumeAsync<T, TConsumer>` also returns failed
  or skipped attempts.
- A consumer has consumed a message once the receive pipeline has finished that delivery
  without a failure. Waits, `Consumed` on a snapshot and `Consumed` on a run all use this
  outcome, so a middleware that fails after the handler returned counts as a failure.
- A session filter narrows the events a session lists. Consumer outcomes and outbox states are
  derived from all events, so a filter does not change them.
- `WaitForFailedAsync<T>` and `Failed<T>()` include failures followed by successful retries.
- `WaitForCountAsync` waits for a minimum count. `ShouldObserveNoneDuringAsync` fails when a
  matching event exists or arrives during a time window. `WaitForQuietPeriodAsync` waits for
  an interval without events. Both are timed checks. A slow broker can still deliver later.
- A failed wait or assertion throws `MessageTrackingException`, also when the tracker no
  longer retains the requested history.

## Substitute an external peer

```csharp
var builder = services.AddMessageBus().AddInMemory()
    .AddTestRequestHandler<FindStock, Stock>(q => new Stock(q.ProductId, Available: true))
    .AddTestEventHandler<OrderPlaced>(o => placed.Add(o.OrderId));
```

Delegate request handlers use the normal command, reply and fault paths. Each
`AddTestEventHandler` call registers an independent subscriber, so a failure in one does not
affect the others. Supply `name` to set the consumer name. Without a name the consumer is
named after the message type and the order of registration, for example
`TestOrderPlacedEventHandler1` and `TestFindStockRequestHandler1`.

## Verify durable effects

`StartMessageBusAsync(ct)` starts all registered messaging services in order. Its handle stops
them in reverse order. For a stopped outbox test use
`StartMessageBusAsync(MessagingWorkers.Runtime, ct)` on a fresh provider. With the EF Core
PostgreSQL outbox, `context.ReadOutboxMessagesAsync(ct)` returns the persisted envelopes, and
`runtime.DeserializeMessage(envelope)` decodes a payload. Use `MessageEnvelopeReader.Parse` for
bytes stored elsewhere.

Each view says what was proven:

| View | Proof |
| --- | --- |
| `Dispatched`, `Published<T>()`, `Sent<T>()`, `Scheduled<T>()` | The application's dispatch completed and no outbox rolled it back. |
| `Staged<T>()` | The message is in an outbox and no outcome was reported yet. |
| `Committed<T>()`, `ShouldHaveCommitted<T>()` | The outbox reported the commit. |
| `RolledBack<T>()` | The outbox reported that the message was not written. |
| `ReachedTransport<T>()`, `ShouldHaveReachedTransport<T>()` | A transport finished sending the message. |
| `Consumed<T>()` | The receive pipeline finished a delivery without a failure. |

`Published<T>()` and `Sent<T>()` exclude scheduled messages, which `Scheduled<T>()` lists.

An outbox reports the outcome `OutboxOutcomeUnknown` when it cannot tell whether a message
was written, for example after a rollback to a savepoint followed by a commit, or a failed
commit. A run does not wait for such a message. The outbox views and the assertions built on
them throw for it with a text that says so. Read the database instead, or use
`ReachedTransport<T>()` or `Consumed<T>()`, which do not depend on the outbox outcome.

Check `WaitForDeliveryAsync` for provider events such as `OutboxCommitted`,
`ScheduleReleased`, `TransportSent` or `InboxDuplicate`. On PostgreSQL, RabbitMQ and Azure
Service Bus, `Acknowledged` or `Released` records a successful transport settlement call. A
skipped or failed settlement has its own event.

## Optional snapshots

Install `CookieCrumble.Mocha` and the CookieCrumble adapter for your test framework.
Use `saga.History.MatchInlineSnapshot(...)`, `run.MatchMarkdownSnapshot()` or
`session.Snapshot().MatchMarkdownSnapshot()`.
Snapshots normalize message IDs and omit payloads, headers and timing. Snapshot a timeline
only when its observed ordering is relevant.
