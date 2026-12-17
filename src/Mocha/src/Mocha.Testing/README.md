# Mocha.Testing

Exercise handlers in isolation, drive a saga one step at a time, or run a configured bus in a test
fixture. The package works with any .NET test framework. These examples use xUnit assertions and
`ct` for the test cancellation token.

```shell
dotnet add package Mocha.Testing
```

```csharp
using Microsoft.Extensions.DependencyInjection;
using Mocha;
using Mocha.Testing;
using Mocha.Transport.InMemory;
```

## Test code that uses IMessageBus

Pass a `TestMessageBus` directly to the subject under test. No worker, transport or database starts.

```csharp
var bus = new TestMessageBus()
    .Respond<FindStock, Stock>(q => new Stock(q.ProductId, Available: true))
    .Acknowledge<Reserve>();

var service = new OrderService(bus);
await service.PlaceOrderAsync(order, ct);

var placed = Assert.Single(bus.Published.OfType<OrderPlaced>());
Assert.Equal(order.Id, placed.OrderId);
Assert.Single(bus.Requested.OfType<FindStock>());
```

Use `RespondAsync<TRequest, TResponse>` for a callback that accepts the request and cancellation
token and returns a `ValueTask<TResponse>`. A request without a configured response or
acknowledgement fails immediately. Matching uses the exact request and response types. Registering
another response for the same pair replaces the previous one.

| Property | Contents |
| --- | --- |
| `Published`, `Sent`, `Requested`, `Replied` | Payloads passed to the corresponding bus method |
| `Messages` | All operations in order, with payload, kind, options and scheduling information |

The lists are snapshots. Payloads are recorded by reference and header dictionaries are copied.
`Clear()` resets recorded operations and schedules while retaining configured responses. Explicit
scheduling records an operation in `Messages` without delivering it. Cancelling a schedule changes
`IsCancelled` on subsequent snapshots and returns `true` only once per token.

For dependency injection, call `services.AddTestMessageBus()` after application registrations.
Within each service provider, `IMessageBus` and `TestMessageBus` then resolve to the same recorder.
Any existing host workers remain registered. Use a bare service collection to run isolated tests.

## Exercise a real message bus

Register a delegate when a test needs a peer service. Multiple event callbacks for a type run
in registration order. For request handlers the last callback for a type wins.

```csharp
var services = new ServiceCollection();
services.AddMessageBus()
    .AddInMemory()
    .AddRequestHandler<FindStock, Stock>(q => new Stock(q.ProductId, Available: true));

await using var provider = services.BuildServiceProvider(validateScopes: true);
await using var running = await provider.StartMessageBusAsync(ct);
await using var scope = provider.CreateAsyncScope();
var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

var stock = await bus.RequestAsync(new FindStock(42), ct);
Assert.Equal(new Stock(42, Available: true), stock);
```

`StartMessageBusAsync` resolves the host's services and starts only `IMessagingHostedService`
instances, including configured outbox and scheduling workers. Disposing the returned handle
stops them in reverse order. Create a fresh provider for each run. A running application host
already manages this lifecycle.

To inspect a stored message, parse its envelope with `MessageEnvelopeReader.Parse` and call
`runtime.DeserializeMessage(envelope)` on the configured `IMessagingRuntime`. The message type
and serializer must be registered on that runtime.

## Wait for a delivery

Register a probe before building the provider. Each wait starts at the beginning of the recorded
history. Multiple waits can match the same event, including one delivered before the wait began.

```csharp
var builder = new ServiceCollection().AddMessageBus().AddInMemory();
var orders = builder.Observe<OrderPlaced>();

await using var provider = builder.Services.BuildServiceProvider();
await using var running = await provider.StartMessageBusAsync(ct);
await using var scope = provider.CreateAsyncScope();
var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
await bus.PublishAsync(new OrderPlaced(42), ct);

var placed = await orders.WaitAsync(o => o.OrderId == 42, cancellationToken: ct);
Assert.Equal(placed, Assert.Single(orders.Messages));
```

The default timeout is ten seconds. Pass `timeout` to change it. A timeout reports the message
type and how many deliveries the predicate examined. To observe a callback directly, pass
`probe.Record` as an `Action<T>` on a new `MessageProbe<T>`.

## Test a saga

Supply a fresh saga definition. Each message goes through its consumer and the in-memory saga
store. The tester captures outbound operations on a `TestMessageBus`. Feed responses to the next
`On` step explicitly.

```csharp
await SagaTester.Create(new CheckoutSaga())
    .Plan()
    .On(new Checkout(11))
    .ExpectState("Pending")
    .ExpectSendMessage<Reserve>((state, message) =>
        Assert.Equal(state.OrderId, message.OrderId))
    .ExpectSendOptions(options => Assert.Null(options.ScheduledTime))
    .On(new Reserved())
    .ExpectState("Completed")
    .ExpectPublishedMessage<Accepted>()
    .ExpectReplyMessage<Receipt>((_, receipt) => Assert.True(receipt.Succeeded))
    .ExpectCompletion()
    .RunAll(ct);
```

Message expectations require exactly one matching operation in the most recent step.
The final state remains available for inspection after the store removes the instance.
`WithState` seeds an existing instance. `WithMetadata` sets its reply address and correlation ID.
`WithDefaultMetadata` uses deterministic test values. Pass a `TimeProvider` to `SagaTester.Create`
to control the times used when scheduling.

`RunAll` disposes the tester even if an expectation fails. For direct access, use
`await using var tester = SagaTester.Create(new CheckoutSaga());`, call
`await tester.ExecuteAsync(message, ct);` for each step, and inspect `tester.State` and
`tester.Bus.Messages` for the full history.
