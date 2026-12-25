---
title: "Reliability"
description: "Configure retries, fault handling, dead-letter routing, the transactional outbox, and the idempotent inbox to build resilient Mocha pipelines."
---

Messaging systems fail. Handlers throw exceptions, brokers go offline, databases lock up, and messages arrive faster than consumers can process them. Mocha's reliability features handle these failures at the infrastructure level so your handler code stays focused on business logic.

```csharp
builder.Services
    .AddMessageBus()
    .AddResilience(policy =>
    {
        policy.On<ValidationException>().DeadLetter();
        policy.Default().Retry().ThenRedeliver();
    })
    .AddCircuitBreaker(opts =>
    {
        opts.FailureRatio = 0.5;
        opts.BreakDuration = TimeSpan.FromSeconds(30);
    })
    .AddConcurrencyLimiter(opts => opts.MaxConcurrency = 10)
    .AddEventHandler<OrderPlacedHandler>()
    .AddEntityFramework<AppDbContext>(p =>
    {
        p.UsePostgresOutbox();
        p.UseTransaction();
        p.UsePostgresInbox();
    })
    .AddRabbitMQ();
```

That configuration adds per-exception retry and redelivery policies, circuit breaking, concurrency limiting, transactional outbox, idempotent inbox, and database transaction wrapping - all as middleware in the receive and dispatch pipelines.

# Delivery guarantees

The outbox and inbox change what delivery guarantee your system provides:

| Configuration       | Guarantee                | What it means                                                                                                                                  |
| ------------------- | ------------------------ | ---------------------------------------------------------------------------------------------------------------------------------------------- |
| Without outbox      | At-most-once             | A message may be lost if the broker or handler crashes after receipt but before processing completes.                                          |
| With outbox         | At-least-once            | Every message is persisted before dispatch. Your handlers may be invoked more than once if a crash occurs between dispatch and acknowledgment. |
| With outbox + inbox | Effectively exactly-once | The outbox guarantees every message is delivered. The inbox skips a delivery once the handler's transaction for that message has committed.    |

At-least-once delivery is the right default for most production systems. Adding the inbox on the consumer side upgrades the guarantee to effectively exactly-once processing - the outbox ensures delivery and the inbox skips a message once the handler's changes for it have been committed. The handler itself can still run again: if it fails before its transaction commits, the inbox claim rolls back with its changes and the redelivery is processed like the first delivery. If you use the outbox without the inbox, design handlers to be idempotent.

The example below follows one `ReserveStock` command that an order service sends through its outbox to an inventory service, which receives it through its inbox. Pick a point where a service crashes, then restart it to see how the outbox and the inbox recover.

<MochaVisual
  name="order-inventory"
  caption="Whichever point fails, the stock goes from 10 to 9 exactly once: the outbox keeps the command until it is dispatched, and the inbox skips a delivery whose changes are already committed."
/>

The inbox covers what the handler writes in the same database transaction. A call to another system, such as a payment provider, and a resubmitted request that arrives as a new message with a new `MessageId` need their own idempotency key. [Exactly-once processing in distributed systems](../../blog/2026-11-29-exactly-once-message-processing.md) walks through both cases.

# The receive pipeline and failure flow

Mocha processes every inbound message through a compiled receive pipeline. The default middleware runs in this order:

```text
TransportCircuitBreaker
  -> ConcurrencyLimiter
    -> Instrumentation
      -> DeadLetter
        -> Fault
          -> Redelivery          <- schedules for later if retries exhausted
            -> CircuitBreaker
              -> Expiry
                -> MessageTypeSelection
                  -> Routing
                    -> Consumer pipeline
                      -> Retry   <- immediate in-process retries
                        -> Transaction middleware (BEGIN)
                          -> Inbox (claim inside transaction)
                            -> Your handler
                        -> Transaction middleware (COMMIT/ROLLBACK)
```

Each middleware can intercept failures from downstream, transform them, or short-circuit the pipeline. The reliability middlewares - dead-letter, fault, circuit breaker, expiry, inbox, and concurrency limiter - are all enabled by default with sensible defaults. You tune them when the defaults do not match your workload.

A [Kafka stream endpoint](./transports/kafka.md#decide-what-happens-when-a-record-fails) retries in place and ignores delayed redelivery. After a [batch exhausts its retries](./handlers-and-consumers.md#when-a-batch-fails), Mocha tries the records one at a time. A record that fails on its own blocks the partition by default. A discard lets later records run without saving a copy. A dead letter lets them run only after Kafka confirms the copy in the group's error topic.

# Handle faults

When your handler throws an exception, Mocha's fault middleware catches it and takes one of two actions depending on the messaging pattern:

**Request/reply flows:** The fault middleware sends a `NotAcknowledgedEvent` back to the caller's response address. This gives the requester an explicit failure signal instead of a timeout.

**Pub/sub and send flows:** The fault middleware forwards the original message envelope to the endpoint's error endpoint with fault metadata in the headers. The headers include the exception type, message, stack trace, and timestamp:

| Header key             | Value                               |
| ---------------------- | ----------------------------------- |
| `fault-exception-type` | Fully qualified exception type name |
| `fault-message`        | Exception message string            |
| `fault-stack-trace`    | Stack trace of the exception        |
| `fault-timestamp`      | ISO 8601 timestamp of the fault     |

The fault middleware marks the message as consumed after handling, which prevents the dead-letter middleware from re-forwarding it.

The fault handler is implemented as the `Fault` middleware in the receive pipeline. See [Middleware and Pipelines](./middleware-and-pipelines.md) for positioning and customization.

## Verify fault behavior

Throw an exception in a handler and inspect the error queue. With RabbitMQ, the error endpoint writes faulted messages to an `_error` queue by convention.

```csharp
public class OrderPlacedHandler : IEventHandler<OrderPlacedEvent>
{
    public ValueTask HandleAsync(
        OrderPlacedEvent message,
        CancellationToken cancellationToken)
    {
        throw new InvalidOperationException("Simulated failure");
    }
}
```

Publish an `OrderPlacedEvent` and check your RabbitMQ management console. The message appears in the error queue with fault headers attached.

# Route unhandled messages to the dead-letter endpoint

The dead-letter middleware is the pipeline's safety net. It runs early in the pipeline (before the fault middleware) and catches any message that reaches the end of the pipeline without being consumed. This covers scenarios the fault middleware does not: messages with no matching consumer, messages that fail during routing, or messages that fall through all middleware without being handled.

When a message is not consumed, the dead-letter middleware forwards the original envelope to the endpoint's error endpoint, preserving all headers and payload for later inspection.

```text
info: Mocha.Middlewares.ReceiveDeadLetterMiddleware[0]
      An exception occurred while processing the message.
      The message will be moved to the error endpoint.
```

The dead-letter middleware logs at `Critical` level when it catches an exception, then forwards the message. If no error endpoint is configured for the receive endpoint, the dead-letter middleware is not activated.

See [Dead Letter Channel](https://www.enterpriseintegrationpatterns.com/patterns/messaging/DeadLetterChannel.html) for the canonical description of this pattern.

# Expire stale messages

Messages can carry a `DeliverBy` timestamp that marks when they become stale. The expiry middleware checks this timestamp before any deserialization or handler work runs. If the current time exceeds `DeliverBy`, the message is silently dropped and marked as consumed - no exception, no dead-letter, no handler invocation.

## Set message expiry on publish

```csharp
await bus.PublishAsync(
    new PriceQuoteEvent { Ticker = "MSFT", Price = 425.30m },
    new PublishOptions
    {
        ExpirationTime = DateTimeOffset.UtcNow.AddMinutes(5)
    },
    cancellationToken);
```

The `ExpirationTime` on `PublishOptions` maps to the `DeliverBy` envelope field. When the message sits in a queue longer than five minutes, the expiry middleware drops it on arrival.

## Set message expiry on send

```csharp
await bus.SendAsync(
    new ProcessPaymentCommand { OrderId = orderId, Amount = 99.99m },
    new SendOptions
    {
        ExpirationTime = DateTimeOffset.UtcNow.AddSeconds(30)
    },
    cancellationToken);
```

For time-sensitive commands, a short expiry prevents stale operations from executing after their validity window.

# Retry failed messages

When a handler throws a transient exception - a database timeout, an HTTP 503, temporary lock contention - retrying the same operation a few hundred milliseconds later often succeeds. The retry middleware re-runs the handler in-process without releasing the concurrency slot or leaving the consumer pipeline.

Retry lives in the **consumer pipeline**, not the receive pipeline. This matters for two reasons:

1. **Only handler failures are retried.** Deserialization errors, unknown message types, and routing failures are almost always permanent. Retrying them wastes time.
2. **Multi-consumer correctness.** When one endpoint routes a message to multiple consumers, only the failing consumer retries. The others are unaffected.

## Add retry with defaults

```csharp
builder.Services
    .AddMessageBus()
    .AddResilience()
    .AddEventHandler<OrderPlacedHandler>()
    .AddRabbitMQ();
```

The parameterless `AddResilience()` registers a catch-all `Default()` rule with both retry and redelivery enabled. Retry defaults to 3 attempts, 200 ms base delay, exponential backoff, jitter enabled, and a 30-second maximum delay. These defaults handle the majority of transient failures without tuning.

## Customize retry behavior

```csharp
builder.Services
    .AddMessageBus()
    .AddResilience(policy =>
    {
        policy.Default()
            .Retry(5, TimeSpan.FromSeconds(1), RetryBackoffType.Exponential)
            .ThenRedeliver();
    })
    .AddEventHandler<OrderPlacedHandler>()
    .AddRabbitMQ();
```

## Use explicit retry intervals

When you need precise control over each delay, pass an array of intervals. The array length determines the number of retries.

```csharp
builder.Services
    .AddMessageBus()
    .AddResilience(policy =>
    {
        policy.Default().Retry(
        [
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromMilliseconds(500),
            TimeSpan.FromSeconds(2)
        ]).ThenRedeliver();
    })
    .AddEventHandler<OrderPlacedHandler>()
    .AddRabbitMQ();
```

## Handle different exceptions differently

Not every exception should be retried. Validation errors, authorization failures, and other permanent errors waste retry budget. Use `AddResilience` to define per-exception handling strategies.

```csharp
builder.Services
    .AddMessageBus()
    .AddResilience(policy =>
    {
        // Never retry validation failures - route to error endpoint
        policy.On<ValidationException>().DeadLetter();

        // Never retry non-transient database errors
        policy.On<DbException>(ex => !ex.IsTransient).DeadLetter();

        // Transient database errors get more retries
        policy.On<DbException>(ex => ex.IsTransient)
            .Retry(5, TimeSpan.FromMilliseconds(200))
            .ThenRedeliver();

        // Everything else: retry then redeliver
        policy.Default().Retry().ThenRedeliver();
    })
    .AddEventHandler<OrderPlacedHandler>()
    .AddRabbitMQ();
```

Exception matching respects inheritance. `On<DbException>()` also matches `NpgsqlException` and any other `DbException` subclass. When multiple rules match, the most specific type wins - the same precedence as C# `catch` blocks.

For the full API including predicates, conditional policies, and escalation chains, see [Exception Policies](./exception-policies.md).

## Override retry per consumer

The bus-level exception policy applies to all consumers. Override it for specific consumers that need different behavior. See [Handlers and Consumers](./handlers-and-consumers.md) for the full consumer configuration API.

```csharp
builder.Services
    .AddMessageBus()
    .AddResilience() // bus-level: default retry + redelivery for all consumers
    .AddEventHandler<OrderHandler>(consumer =>
    {
        // This consumer: 10 retries with longer delay, then redeliver
        consumer.AddResilience(policy =>
        {
            policy.Default()
                .Retry(10, TimeSpan.FromSeconds(2))
                .ThenRedeliver();
        });
    })
    .AddEventHandler<NotificationHandler>(consumer =>
    {
        // This consumer: skip retry, redeliver only
        consumer.AddResilience(policy =>
        {
            policy.Default().Redeliver();
        });
    })
    .AddRabbitMQ();
```

Consumer-level policies replace the bus-level policies entirely for that consumer - they are not merged. If you need a bus-level rule to also apply at the consumer level, include it in the consumer-level configuration.

## Retry defaults reference

| Setting   | Default value |
| --------- | ------------- |
| Attempts  | 3             |
| Delay     | 200 ms        |
| Backoff   | Exponential   |
| Jitter    | Enabled       |
| Max delay | 30 seconds    |

### RetryBackoffType values

| Value         | Formula                   | Example (Delay = 200 ms) |
| ------------- | ------------------------- | ------------------------ |
| `Constant`    | `Delay`                   | 200 ms, 200 ms, 200 ms   |
| `Linear`      | `Delay * attempt`         | 200 ms, 400 ms, 600 ms   |
| `Exponential` | `Delay * 2^(attempt - 1)` | 200 ms, 400 ms, 800 ms   |

# Redeliver failed messages

Retry handles transient blips that resolve in milliseconds. Some failures take longer - a downstream service is deploying, a database is recovering from a failover, an external API is rate-limiting. For these, you need **redelivery**: reschedule the message for later delivery through the transport.

Redelivery lives in the **receive pipeline**, not the consumer pipeline. This matters for two reasons:

1. **Single decision point.** When an endpoint has multiple consumers, you want one redelivery decision per message, not one per consumer.
2. **Releases the concurrency slot.** Retry holds the slot while waiting. Redelivery returns the message to the transport and frees the slot for other messages.

Redelivery uses Mocha's [scheduling infrastructure](./scheduling.md) to schedule the message for future delivery. The message re-enters the full receive pipeline when it arrives - fresh routing, fresh consumer invocations, fresh retry attempts.

```text
Receive pipeline:

  Fault
    -> Redelivery
      -> CircuitBreaker
        -> ... (rest of pipeline)

All retries exhausted -> exception propagates to Redelivery
  -> redelivery attempts remaining -> schedule for later delivery
  -> redelivery exhausted -> exception propagates to Fault -> error endpoint
```

## Add redelivery with defaults

Redelivery is included when you call `AddResilience()` without arguments or when you chain `.ThenRedeliver()` in an escalation chain.

```csharp
builder.Services
    .AddMessageBus()
    .AddResilience() // Default() rule enables both retry and redelivery
    .AddEventHandler<OrderPlacedHandler>()
    .AddRabbitMQ();
```

The default redelivery schedule is three attempts at 5 minutes, 15 minutes, and 30 minutes with jitter enabled and a 1-hour maximum delay.

## Use custom redelivery intervals

```csharp
builder.Services
    .AddMessageBus()
    .AddResilience(policy =>
    {
        policy.Default().Retry().ThenRedeliver(
        [
            TimeSpan.FromSeconds(30),
            TimeSpan.FromMinutes(5),
            TimeSpan.FromMinutes(30)
        ]);
    })
    .AddEventHandler<OrderPlacedHandler>()
    .AddRabbitMQ();
```

The array length determines the number of redelivery attempts. Each element is the delay before that attempt.

## Use calculated redelivery delays

Instead of explicit intervals, configure a number of attempts and a base delay:

```csharp
builder.Services
    .AddMessageBus()
    .AddResilience(policy =>
    {
        policy.Default()
            .Retry()
            .ThenRedeliver(5, TimeSpan.FromMinutes(2));
    })
    .AddEventHandler<OrderPlacedHandler>()
    .AddRabbitMQ();
```

## Redeliver without retry

To skip retry entirely and go straight to redelivery, use `.Redeliver()` directly:

```csharp
builder.Services
    .AddMessageBus()
    .AddResilience(policy =>
    {
        policy.Default().Redeliver();
    })
    .AddEventHandler<OrderPlacedHandler>()
    .AddRabbitMQ();
```

When `.Redeliver()` is called without `.Retry()` first, retry is disabled for that rule. The handler failure goes straight to redelivery scheduling.

## Override redelivery per endpoint

Override exception policies at the transport level for more granular control. Transport-level policies replace the bus-level policies entirely for all endpoints on that transport.

```csharp
builder.Services
    .AddMessageBus()
    .AddResilience() // bus-level default
    .AddRabbitMQ(transport =>
    {
        transport.AddResilience(policy =>
        {
            // Override for this transport: longer redelivery intervals
            policy.Default().Retry().ThenRedeliver(
            [
                TimeSpan.FromMinutes(10),
                TimeSpan.FromMinutes(30),
                TimeSpan.FromHours(1)
            ]);
        });
    });
```

Disable redelivery for a specific transport by configuring retry-only:

```csharp
transport.AddResilience(policy =>
{
    policy.Default().Retry();
});
```

## Redelivery defaults reference

| Setting   | Default value         |
| --------- | --------------------- |
| Intervals | 5 min, 15 min, 30 min |
| Jitter    | Enabled               |
| Max delay | 1 hour                |

# Combine retry and redelivery

The two tiers compose naturally through escalation chains. When both are configured, a message goes through immediate retry first. If all retries are exhausted, the exception propagates up from the consumer pipeline to the receive pipeline, where redelivery catches it and schedules the message for later delivery. On the next delivery round, the full retry cycle runs again.

```text
Message arrives
  |
  +- Consumer pipeline: Retry
  |    +- Attempt 1 -> handler throws -> retry
  |    +- Attempt 2 -> handler throws -> retry
  |    +- Attempt 3 -> handler throws -> retry
  |    +- Attempt 4 -> handler throws -> retries exhausted, exception propagates
  |
  +- Receive pipeline: Redelivery
  |    +- Schedule message for delivery in 5 minutes
  |
  +- ... 5 minutes later, message re-enters pipeline ...
  |
  +- Consumer pipeline: Retry
  |    +- Attempt 1 -> handler throws -> retry
  |    +- ...
  |    +- Attempt 4 -> retries exhausted, exception propagates
  |
  +- Receive pipeline: Redelivery
  |    +- Schedule message for delivery in 15 minutes
  |
  +- ... continues until redelivery attempts exhausted ...
  |
  +- Fault middleware -> error endpoint (dead letter)
```

The total number of handler invocations before a message reaches the error endpoint:

```text
Total attempts = (retry attempts + 1) x (redelivery attempts + 1)
```

With the defaults (3 retries, 3 redeliveries): `(3 + 1) x (3 + 1) = 16` total handler invocations.

```csharp
builder.Services
    .AddMessageBus()
    .AddResilience(policy =>
    {
        policy.Default()
            .Retry(5, TimeSpan.FromSeconds(1), RetryBackoffType.Exponential)
            .ThenRedeliver(
            [
                TimeSpan.FromMinutes(5),
                TimeSpan.FromMinutes(15),
                TimeSpan.FromMinutes(30)
            ]);
    })
    .AddEventHandler<OrderPlacedHandler>()
    .AddRabbitMQ();
```

With this configuration: `(5 + 1) x (3 + 1) = 24` total handler invocations before dead-letter.

> [!NOTE]
> Request/reply messages skip redelivery. Redelivery does not apply to request/reply messages. The caller is waiting synchronously for a response - scheduling the message for delivery minutes later would cause a timeout. When a request/reply handler fails after retry exhaustion, the exception propagates directly to the fault middleware, which sends a `NotAcknowledgedEvent` back to the caller. Immediate retry still applies to request/reply handlers.

# Inspect retry state in handlers

Handlers can access the current retry state through the context features. This is useful for graceful degradation - trying a primary path on the first attempt and falling back to an alternative on subsequent retries.

```csharp
public class PaymentConsumer(ILogger<PaymentConsumer> logger) : IConsumer<ProcessPayment>
{
    public async ValueTask ConsumeAsync(IConsumeContext<ProcessPayment> context)
    {
        var state = context.Features.Get<RetryFeature>();

        if (state is { ImmediateRetryCount: > 2 })
        {
            logger.LogWarning(
                "Primary gateway failed after {Retries} retries, using fallback",
                state.ImmediateRetryCount);
            await ProcessViaFallbackGatewayAsync(context.Message);
            return;
        }

        if (state is { DelayedRetryCount: > 0 })
        {
            logger.LogWarning(
                "Processing after {Redeliveries} redeliveries",
                state.DelayedRetryCount);
        }

        await ProcessPaymentAsync(context.Message);
    }
}
```

`RetryFeature` is `null` when `AddResilience()` is not configured. When present, it exposes two properties:

| Property              | Type  | Description                                                                                |
| --------------------- | ----- | ------------------------------------------------------------------------------------------ |
| `ImmediateRetryCount` | `int` | Number of immediate retries so far in this delivery round. `0` on the initial attempt.     |
| `DelayedRetryCount`   | `int` | Number of redelivery rounds completed. Read from the `delayed-retry-count` message header. |

## Retry and sagas

[Sagas](./sagas.md) are consumers, so retry and redelivery apply automatically - no special configuration needed. Each saga handler invocation runs inside a saga transaction. If the handler throws, the transaction is never committed and all state changes are discarded. On the next retry attempt, the saga state is loaded fresh from the store.

This means retry is safe for sagas by default. You do not need to worry about partial state mutations leaking between retry attempts.

Redelivery is also safe. When a redelivered message arrives, a new transaction starts and the saga state is loaded at whatever state the last successful commit left it.

# Troubleshoot retry and redelivery

## "My handler runs more times than expected"

Check both retry and redelivery. With both configured, the total handler invocations are `(retry attempts + 1) x (redelivery attempts + 1)`. Three retries with three redeliveries means 16 total invocations, not 6. Use the [formula above](#combine-retry-and-redelivery) to calculate the exact count.

## "Retry does not work for my consumer"

`AddResilience()` must be called at the bus level (or on the specific consumer) to register the retry middleware in the consumer pipeline. Adding a consumer-level policy without a bus-level or consumer-level `AddResilience()` call has no effect - the middleware is not in the pipeline.

## "Redelivery fails at startup"

Redelivery uses Mocha's [scheduling infrastructure](./scheduling.md). If your transport does not support scheduling or the scheduling store is not configured, redelivery cannot schedule messages for later delivery. Check that your transport is configured with scheduling support.

## "Validation exceptions are being retried"

Use `AddResilience` to route permanent failures directly to the error endpoint:

```csharp
builder.Services
    .AddMessageBus()
    .AddResilience(policy =>
    {
        policy.On<ValidationException>().DeadLetter();
        policy.Default().Retry().ThenRedeliver();
    })
    .AddEventHandler<OrderPlacedHandler>()
    .AddRabbitMQ();
```

See [Exception Policies](./exception-policies.md) for the full per-exception configuration API, including predicates, terminal actions, and escalation chains.

## "Request/reply messages are not redelivered"

This is by design. Redelivery skips request/reply messages because the caller is waiting for a synchronous response. Immediate retry still applies. See the [note above](#combine-retry-and-redelivery) for details.

# Limit concurrency

The concurrency limiter middleware restricts how many messages a receive endpoint processes in parallel.

```csharp
builder.Services
    .AddMessageBus()
    .AddConcurrencyLimiter(opts => opts.MaxConcurrency = 10)
    .AddEventHandler<OrderPlacedHandler>()
    .AddRabbitMQ();
```

The default `MaxConcurrency` is `Environment.ProcessorCount * 2`. Set it lower when your handlers access shared resources with limited capacity (database connection pools, external APIs with rate limits), or higher when handlers are I/O-bound and the resource can handle more parallel work.

The concurrency limiter is enabled by default. To disable it for a specific scope, set `Enabled` to `false`:

```csharp
builder.Services
    .AddMessageBus()
    .AddConcurrencyLimiter(opts => opts.Enabled = false)
    .AddEventHandler<OrderPlacedHandler>()
    .AddRabbitMQ();
```

## Configuration scoping

Both the concurrency limiter and circuit breaker resolve configuration using scope precedence: **endpoint > transport > bus**. The most specific scope wins.

Configure at the bus level to set a global default:

```csharp
builder.Services
    .AddMessageBus()
    .AddConcurrencyLimiter(opts => opts.MaxConcurrency = 10)
    .AddRabbitMQ();
```

Override at the transport or endpoint level for more granular control. Transport and endpoint descriptors accept the same `.AddConcurrencyLimiter()` extension:

```csharp
builder.Services
    .AddMessageBus()
    .AddConcurrencyLimiter(opts => opts.MaxConcurrency = 20) // bus-level default
    .AddRabbitMQ(transport =>
    {
        transport.AddConcurrencyLimiter(opts => opts.MaxConcurrency = 5); // override for RabbitMQ
    });
```

# Configure the circuit breaker

The circuit breaker middleware stops processing messages when the failure rate exceeds a threshold. It uses [Polly](https://github.com/App-vNext/Polly) internally and follows the standard circuit breaker pattern: **closed** (normal), **open** (rejecting), **half-open** (testing recovery).

The circuit breaker is implemented as the `CircuitBreaker` middleware in the receive pipeline. See [Middleware and Pipelines](./middleware-and-pipelines.md) for positioning and customization.

```csharp
builder.Services
    .AddMessageBus()
    .AddCircuitBreaker(opts =>
    {
        opts.FailureRatio = 0.5;
        opts.MinimumThroughput = 10;
        opts.SamplingDuration = TimeSpan.FromSeconds(10);
        opts.BreakDuration = TimeSpan.FromSeconds(30);
    })
    .AddEventHandler<OrderPlacedHandler>()
    .AddRabbitMQ();
```

When the circuit opens, the middleware pauses message processing for `BreakDuration` before allowing a test message through. If the test succeeds, the circuit closes. If it fails, the circuit stays open for another break period.

## How the circuit breaker evaluates failures

1. During the `SamplingDuration` window, the breaker counts successes and failures.
2. After `MinimumThroughput` messages have been processed, it evaluates the `FailureRatio`.
3. If the ratio of failures to total messages exceeds `FailureRatio`, the circuit opens.
4. After `BreakDuration`, the circuit transitions to half-open and allows one message through.
5. If that message succeeds, the circuit closes. If it fails, the circuit reopens.

## Two circuit breaker scopes

Mocha includes two separate circuit breaker middlewares in the default pipeline:

**Receive-level circuit breaker** (`CircuitBreaker`): Runs inside the pipeline after the dead-letter and fault middlewares. It monitors handler-level failures. Configure it with `.AddCircuitBreaker()` on the host builder.

**Transport-level circuit breaker** (`TransportCircuitBreaker`): Runs at the very start of the pipeline, before the concurrency limiter. It monitors transport-level connectivity failures with a lower default failure ratio (10%). Configure it through the transport's options.

The transport breaker protects against cascading failures when the broker itself is degraded. The receive-level breaker protects against application-level handler failures. Both use Polly's `CircuitBreakerStrategyOptions` internally.

# Guarantee delivery with the transactional outbox

The transactional outbox solves the dual-write problem: when your handler writes to a database and publishes a message, either operation can fail independently.

- If the database commits but the publish fails, the event is lost - downstream consumers never see it.
- If the publish succeeds but the database rolls back, the event describes state that never existed.

The outbox writes messages to the same database transaction as your business data. A background processor picks up persisted messages and dispatches them to the transport, providing at-least-once delivery guarantees.

```mermaid
sequenceDiagram
    participant H as Handler
    participant DB as Outbox Table
    participant P as Outbox Processor
    participant T as Transport

    H->>DB: Write business data + outbox message<br/>(same transaction)
    DB-->>H: Transaction committed
    P->>DB: Read pending outbox messages
    P->>T: Dispatch message to transport
    T-->>P: Acknowledged
    P->>DB: Delete outbox message
```

See [Transactional Outbox](https://microservices.io/patterns/data/transactional-outbox.html) and [Guaranteed Delivery](https://www.enterpriseintegrationpatterns.com/patterns/messaging/GuaranteedMessaging.html) for the canonical pattern descriptions.

## Set up the Postgres outbox

**1. Add the NuGet packages.**

```shell
dotnet add package Mocha.EntityFrameworkCore
dotnet add package Mocha.EntityFrameworkCore.Postgres
```

**2. Add the `OutboxMessage` entity to your DbContext.**

```csharp
using Microsoft.EntityFrameworkCore;
using Mocha.Outbox;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<OutboxMessage> OutboxMessages { get; set; }

    public DbSet<Order> Orders { get; set; }

    public DbSet<Invoice> Invoices { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.AddPostgresOutbox();
}
```

`OutboxMessage` has seven columns: `Id` (Guid), `Envelope` (JsonDocument stored as JSON), `TimesSent` (int), `CreatedAt` (DateTime), `TransactionId` (nullable Guid), the ID of the transaction that wrote the message, `OrderingKey` (nullable string), the [ordering key](#order-messages-across-transactions) of the message, and `SequenceNumber` (long), a number that the database assigns on insert. EF Core discovers the table name, schema, and column mappings from your model.

A model that maps `OutboxMessage` only through a `DbSet` gets no index on `TransactionId` and `OrderingKey`. Call `modelBuilder.AddPostgresOutbox()`, or add one index over `TransactionId` and `Id` and one over `OrderingKey` and `SequenceNumber`.

**3. Register the outbox and transaction middleware.**

```csharp
builder.Services
    .AddMessageBus()
    .AddEventHandler<OrderPlacedHandler>()
    .AddEntityFramework<AppDbContext>(p =>
    {
        p.UsePostgresOutbox();
        p.UseTransaction();
    })
    .AddRabbitMQ();
```

| Call                             | Purpose                                                                                            |
| -------------------------------- | -------------------------------------------------------------------------------------------------- |
| `AddEntityFramework<TContext>()` | Registers your DbContext with the bus for persistence features.                                    |
| `UsePostgresOutbox()`            | Registers the Postgres outbox processor, background worker, and `IMessageOutbox`.                  |
| `UseTransaction()`               | Wraps each consumer invocation in a database transaction (commit on success, rollback on failure). |

**4. Publish inside a transaction.**

With the outbox enabled, calls to `PublishAsync`, `SendAsync`, and `ReplyAsync` inside a handler persist the message envelope to the outbox table within the same database transaction. The outbox dispatch middleware intercepts these calls and writes to `IMessageOutbox` instead of the transport.

```csharp
public class OrderPlacedHandler(AppDbContext dbContext, IMessageBus bus)
    : IEventHandler<OrderPlacedEvent>
{
    public async ValueTask HandleAsync(
        OrderPlacedEvent message,
        CancellationToken cancellationToken)
    {
        var invoice = new Invoice { OrderId = message.OrderId, Amount = message.Amount };
        dbContext.Invoices.Add(invoice);

        // This write goes to the outbox table, not directly to the transport
        await bus.PublishAsync(
            new InvoiceCreatedEvent { InvoiceId = invoice.Id },
            cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);
        // Transaction commits both the invoice AND the outbox message atomically
    }
}
```

After the transaction commits, the outbox processor dispatches the new message to the transport. A save or commit through EF Core that writes an outbox message wakes the outbox processor at once.

A handler that runs under `UseTransaction()` sends the messages it wrote as soon as its transaction has committed, in the order they were published, and before the handled message is acknowledged. If that send fails, the outbox processor sends the remaining messages later, and the handler does not run again.

Without a notification, the outbox processor waits up to ten seconds before checking the database for messages to send. Configure this wait with `UsePostgresOutbox(options => options.PollingInterval = TimeSpan.FromSeconds(1))`.

The outbox processor sends up to ten transactions at the same time. Each one uses a database connection while it is sent. Change the limit with `UsePostgresOutbox(options => options.MaxConcurrency = 4)`. With a value of `1`, the outbox processor sends one transaction at a time. The limit does not apply to handlers that send their own messages after the commit, and no value of `MaxConcurrency` orders the messages of different transactions. See [Order messages across transactions](#order-messages-across-transactions).

## Transaction requirements

By default, the outbox requires a transaction for `PublishAsync` and `SendAsync`. Without an open database transaction on the DbContext or an ambient `TransactionScope`, these calls throw an `InvalidOperationException` and no message is written. Replies and faults are written without a transaction. Messages from [`DbContextOutbox.PublishAsync`](#publish-with-savechanges) are written by `SaveChanges` and do not require an explicit transaction when EF automatic transactions are enabled.

With more than one outbox context, `IMessageBus` publishes and sends, and the replies and faults Mocha sends from handlers, use the outbox of the first context registered with `UsePostgresOutbox()`. The transaction must be open on that context. A transaction on another DbContext does not satisfy this requirement, and `UseTransaction()` on another context does not cover `IMessageBus` publishes. To publish in the transaction of another context, use `dbContext.Outbox(bus)` on it. `dbContext.Outbox(bus)` always uses the context it is called on. Each outbox context has its own outbox processor.

Inside a transaction, the message is written to the outbox table as part of that transaction. Consumers get a transaction from `UseTransaction()`, and mediator handlers from `UseEntityFrameworkTransactions<TContext>()`. In other code, open one on the DbContext:

```csharp
await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

dbContext.Orders.Add(order);
await bus.PublishAsync(new OrderPlacedEvent { OrderId = order.Id }, cancellationToken);
await dbContext.SaveChangesAsync(cancellationToken);

await transaction.CommitAsync(cancellationToken);
```

To publish outside a transaction, set `RequireTransaction` to `false`:

```csharp
builder.Services
    .AddMessageBus()
    .AddEntityFramework<AppDbContext>(p =>
    {
        p.UsePostgresOutbox(o => o.RequireTransaction = false);
    })
    .AddRabbitMQ();
```

With `RequireTransaction` set to `false`, a message published outside a transaction is written to the outbox table immediately and dispatched right away, independent of any later `SaveChangesAsync`. Inside a transaction, it is still written as part of that transaction.

`PostgresOutboxOptions` also supports named options configuration. The options name is the DbContext type's full name:

```csharp
using Mocha.Outbox;

builder.Services.Configure<PostgresOutboxOptions>(
    typeof(AppDbContext).FullName!,
    options => options.RequireTransaction = false);
```

## Publish with SaveChanges

`dbContext.Outbox(bus)` returns a `DbContextOutbox` for that DbContext instance. `PublishAsync` does not send anything: it serializes the message and adds it to the context as a new outbox row, the same way `dbContext.Orders.Add(order)` adds an entity. The context's next `SaveChanges` or `SaveChangesAsync` writes that row together with the entity changes in one transaction. After the transaction commits, the outbox processor delivers the message. If the transaction rolls back, the row rolls back with it and nothing is sent.

```csharp
using Mocha.EntityFrameworkCore;

app.MapPost("/orders/{id:guid}/cancel", async (
    Guid id,
    AppDbContext dbContext,
    IMessageBus bus,
    CancellationToken cancellationToken) =>
{
    var order = await dbContext.Orders.FindAsync([id], cancellationToken);
    order!.Status = OrderStatus.Cancelled;

    DbContextOutbox outbox = dbContext.Outbox(bus);
    await outbox.PublishAsync(
        new OrderCancelledEvent { OrderId = id },
        cancellationToken);

    await dbContext.SaveChangesAsync(cancellationToken);
    return Results.NoContent();
});
```

Publish before you save. A message published after the last `SaveChanges` stays in the context and is not written. Inside a handler that uses `UseTransaction()`, call `SaveChanges` after publishing as well: the middleware commits the transaction but does not save for you.

`outbox.PublishAsync` runs your dispatch middleware with the services of the `bus` you pass in: scoped middleware can resolve request-specific services, and the bus propagates the active consumer's conversation and causation identifiers. Supply explicit message metadata through `PublishOptions.Headers` or `SendOptions.Headers`. Use `outbox.SendAsync` for a message routed to one destination.

Pass the `IMessageBus` that Mocha registers. `dbContext.Outbox(bus)` throws an `InvalidOperationException` for a bus that wraps or replaces Mocha's `IMessageBus`, such as a decorator. To add behavior to every outgoing message, register [dispatch middleware](./middleware-and-pipelines.md#dispatch-middleware): it runs for `IMessageBus` and for `dbContext.Outbox(bus)`.

Use `dbContext.Outbox(bus)` when you call `SaveChanges` without opening a transaction yourself: in endpoints and jobs, with contexts from a factory or pool, and with any context other than the first one registered with `UsePostgresOutbox()`. When a transaction is already open on that first context, through `UseTransaction()` or `BeginTransactionAsync`, `bus.PublishAsync` works as well and writes the message to the outbox table right away, as part of that transaction (see [Transaction requirements](#transaction-requirements)).

### Supported contexts

The context must be created through dependency injection (`AddDbContext`, `AddDbContextFactory`, `AddDbContextPool`, or `AddPooledDbContextFactory`), or constructed with options resolved from dependency injection. Options built by hand are not supported, and `dbContext.Outbox(bus)` throws an `InvalidOperationException` for such a context, as it does for a context type without `UsePostgresOutbox()`.

> [!WARNING]
> The outbox processor of a context type reads the database and the outbox table of the context that dependency injection resolves for that type. A message staged on a context instance that connects to another database, or maps the outbox to another table, is not delivered. For another database, register a separate DbContext type with `AddEntityFramework<TContext>(p => p.UsePostgresOutbox())`.

For example, register a pooled factory and create a context directly:

```csharp
builder.Services
    .AddMessageBus()
    .AddEntityFramework<AppDbContext>(p => p.UsePostgresOutbox());

builder.Services.AddPooledDbContextFactory<AppDbContext>(options =>
    options.UseNpgsql(connectionString));
```

```csharp
await using var dbContext = await factory.CreateDbContextAsync(cancellationToken);
DbContextOutbox outbox = dbContext.Outbox(bus);

var order = new Order { Id = Guid.NewGuid() };
dbContext.Orders.Add(order);

await outbox.PublishAsync(
    new OrderPlacedEvent { OrderId = order.Id },
    cancellationToken);

await dbContext.SaveChangesAsync(cancellationToken);
```

The message is serialized when `PublishAsync` returns, so a key that the database generates during the save is not set yet. Use client-generated keys, as above, so the message can carry the key before the save.

`PublishOptions` and `SendOptions` can set an expiration time or a `ScheduledTime`. See [Schedule with SaveChanges](./scheduling.md#schedule-with-savechanges) for how scheduled messages are stored, handed to the scheduler, and delivered.

Multiple contexts have independent save and transaction boundaries, including inside a handler. `UseTransaction()` manages the configured context in the handler scope. Additional factory-created contexts do not join that transaction. If one commits and the handler later fails, that commit remains, and a handler retry can repeat the work. Make such work idempotent, or enlist the contexts in a shared transaction.

### Edge cases

A staged message is tracked like an entity added with `dbContext.Add`. A failed save keeps it for another save, and a successful save leaves it tracked as `Unchanged` until the context is disposed or `ChangeTracker.Clear()` is called. A message that is never saved is not sent: `ChangeTracker.Clear()`, disposing the context, and returning a pooled context discard it. Each `outbox.PublishAsync` call stages a separate message, even for the same event object. Using the outbox after the context was disposed or returned to its pool throws an `ObjectDisposedException`.

- If `outbox.PublishAsync` or `outbox.SendAsync` throws, its message is not staged, also when dispatch middleware fails after calling `next`. Messages staged by earlier calls and other pending changes stay in the context.
- Inside `Database.CreateExecutionStrategy().ExecuteAsync(...)`, create the context inside the delegate or call `ChangeTracker.Clear()` at its start. Otherwise a retried attempt stages the message again. The same applies to mediator handlers under `UseEntityFrameworkTransactions<TContext>()` with a retrying execution strategy, because a retry runs the handler again on the same context. Consumers retried by `UseResilience()` get a new scope for each attempt.
- With `AutoTransactionBehavior.Never`, saving staged messages throws an `InvalidOperationException` unless the context's connection takes part in a transaction: an explicit transaction, a transaction enlisted with `Database.EnlistTransaction`, or an ambient transaction that the connection joins. The transaction can begin after the messages are staged. A message that a `SavingChanges` interceptor stages during the save is not covered by this check.
- `SaveChanges(acceptAllChangesOnSuccess: false)` and its asynchronous equivalent leave saved messages in the `Added` state until `ChangeTracker.AcceptAllChanges()` is called. Saving again before that inserts them again: if the outbox processor already sent them they are delivered twice, otherwise the save fails with a duplicate-key error.
- Rolling back an outer transaction after an accepted save does not restore entity or outbox tracking state. Retry with a new unit of work, or save with `acceptAllChangesOnSuccess: false` and call `ChangeTracker.AcceptAllChanges()` after the transaction commits.
- A `SaveChangesAsync` override can await `outbox.PublishAsync` before calling `base.SaveChangesAsync`, and a `SavingChangesAsync` interceptor can await it to include messages in the current save. Messages published from a `SavedChangesAsync` interceptor are written by the next save.

> [!NOTE]
> The outbox guarantees at-least-once delivery. Your handlers may be invoked more than once for the same message if the outbox dispatches successfully but the transport acknowledgment is lost before the message is deleted from the outbox table. You can handle this in two ways: design handlers to be idempotent manually (see the [Idempotent Consumer](https://microservices.io/patterns/communication-style/idempotent-consumer.html) pattern), or enable the [inbox](#deduplicate-messages-with-the-transactional-inbox) on the receiving side to let Mocha deduplicate automatically.

## Use execution strategy resilience

For transient database failures such as connection drops or deadlocks, add execution strategy wrapping:

```csharp
builder.Services
    .AddMessageBus()
    .AddEventHandler<OrderPlacedHandler>()
    .AddEntityFramework<AppDbContext>(p =>
    {
        p.UsePostgresOutbox();
        p.UseResilience(); // Wraps consumer execution with the EF Core execution strategy
        p.UseTransaction();
    })
    .AddRabbitMQ();
```

`UseResilience()` wraps the consumer middleware pipeline in the DbContext's configured execution strategy, enabling automatic retries for transient database errors.

## Order messages across transactions

Messages of one transaction are sent in the order they were published. To also order messages that different transactions publish, give their message type an ordering key with `UseOutboxOrderingKey<T>()`:

```csharp
using Mocha.Outbox;

builder.Services
    .AddMessageBus()
    .AddMessage<ProductCreatedEvent>(m => m
        .UseOutboxOrderingKey<ProductCreatedEvent>(e => $"product:{e.ProductId}"))
    .AddMessage<ProductUpdatedEvent>(m => m
        .UseOutboxOrderingKey<ProductUpdatedEvent>(e => $"product:{e.ProductId}"))
    .AddEntityFramework<AppDbContext>(p =>
    {
        p.UsePostgresOutbox();
        p.UseTransaction();
    })
    .AddRabbitMQ();
```

The outbox sends messages with the same key one at a time, in the order they were written to the outbox table. A message is sent after every older message with its key was sent, by any application instance. This applies to the outbox processor and to handlers that send their messages after the commit. Messages with different keys are still sent at the same time.

- The key is a string that all message types of an outbox table share. In the example, both events of a product are ordered together. Add a prefix, such as `product:`, to keep the IDs of different entities apart.
- Return `null` to send a message without an ordering key.
- To set the key for a single message, pass it as a string in the `x-ordering-key` header of `PublishOptions.Headers` or `SendOptions.Headers`. A key from `UseOutboxOrderingKey<T>()` replaces the header.
- The key is sent to consumers in the `x-ordering-key` header, so do not put sensitive data in it. A reply does not take over the key of its request.
- A constant key orders all messages that use it, and only one of them is sent at a time.
- An ordering key does not apply to a message with a `ScheduledTime`.

Two transactions that write messages with the same key at the same time have no defined order. Make sure that one transaction commits before the next one reads the entity and publishes, for example with an [EF Core concurrency token](https://learn.microsoft.com/ef/core/saving/concurrency) on the entity.

The order comes from the identity sequence of the `SequenceNumber` column. Gaps in the sequence do not affect the order. Two changes to the sequence do:

- Keep the sequence cache at `1`, the PostgreSQL default. With a larger cache, every connection reserves its own block of numbers, and a later message can get a lower number.
- Before you reset the sequence, or move to a database that does not continue it, for example with logical replication, let the outbox send all pending messages. Otherwise new messages can be sent before older pending messages with the same key.

A message that cannot be sent holds back all later messages with its key, and the later messages of their transactions, until it is sent. A reply that a handler sends after an ordered message waits with it. See [How the outbox processor works](#how-the-outbox-processor-works) for how failed messages are retried and logged.

The ordering key covers sending. To also process the messages in order, the receiving endpoint must handle one message at a time, for example with `MaxConcurrency(1)`, and only one application instance may consume from the queue at a time. Retries with redelivery change the order in which messages are processed.

A custom implementation of `IMessageOutbox` finds the key in the `x-ordering-key` header of the envelope and must apply it itself.

## How the outbox processor works

The outbox processor is a background hosted service (`IHostedService`). Each outbox context has its own processor and its own `IOutboxSignal`. A transaction that wrote an outbox message signals the processor of its context when it commits through EF Core, and so does a save that writes one outside a database transaction. Inside an ambient `TransactionScope`, the signal is raised when the ambient transaction completes. The processor reads pending `OutboxMessage` rows, deserializes the envelope, hands a message whose scheduled time is still in the future to the scheduling store of its transport, and sends every other message directly to the transport.

Dispatch middleware runs once per message, when the message is written to the outbox. The processor does not run dispatch middleware again when it sends the stored envelope.

The processor delivers up to `MaxConcurrency` transactions at the same time, and the messages of one transaction one at a time. Messages published in one database transaction or one `TransactionScope` are sent in the order they were published. Messages staged with `dbContext.Outbox(bus)` and written by one `SaveChanges` call without a transaction also form one transaction. A message that the bus writes without a transaction is its own transaction. Between transactions, only messages with the same [ordering key](#order-messages-across-transactions) are sent in order.

Each batch runs in one database transaction of the processor. It sends up to 100 messages of a transaction, deletes the sent messages, and commits. A larger transaction continues in the next batch, in order.

When a dispatch fails, the processor stops that transaction. It keeps the failed message and all later messages of the transaction in the table until the failed message is dispatched. Later messages with the same ordering key as one of these messages wait as well. Other transactions continue.

Several application instances can run the processor on one table. One transaction is delivered by one instance at a time.

Delivery is at-least-once. After a crash, up to one batch can be sent again.

The `TimesSent` column counts dispatch attempts. If a dispatch fails, the processor dispatches the message again after 10 seconds, until it succeeds, and logs every failed attempt. At every 10th failed attempt of a message it also writes a `Critical` entry that names the outbox row, the message ID, the message type, and the destination. Messages are deleted from the outbox table after successful dispatch.

## Message kinds the outbox stores

The outbox middleware only stores messages of kind `Publish`, `Send`, `Reply`, or `Fault`. Other message kinds are sent to the transport without outbox persistence.

# Deduplicate messages with the transactional inbox

The transactional outbox guarantees at-least-once delivery. The transactional inbox completes the picture: it provides exactly-once processing by deduplicating messages on the receiving side.

When a transport redelivers a message - because of a broker retry, a network hiccup, or an outbox re-dispatch - the inbox detects the duplicate `MessageId` and silently skips it. A handler that fails before its transaction commits runs again on the redelivery, because its claim rolls back with its changes.

Deduplication is scoped per consumer type: when a message is routed to multiple handlers, each handler independently claims and processes the message. The inbox uses a composite key of `(MessageId, ConsumerType)` so that handler A and handler B each process the same message exactly once, even though they share the same inbox table.

For a stream endpoint, the consumer part of the key also includes the transport name, topic and consumer group. A new group can replay the same records. To prevent duplicate database changes after a rebalance, use the same transaction for the inbox and the handler's changes, and [keep inbox entries](#configure-inbox-retention) for as long as the records might run again.

```mermaid
sequenceDiagram
    participant T as Transport
    participant TX as Transaction Middleware
    participant I as Inbox Middleware
    participant DB as Inbox Table
    participant H as Handler

    T->>TX: Deliver message (MessageId: abc-123)
    TX->>TX: BEGIN TRANSACTION
    TX->>I: Pass to inbox
    I->>DB: TryClaimAsync("abc-123", "OrderPlacedHandler") [inside transaction]
    DB-->>I: true (claimed)
    I->>H: Process message
    H->>DB: Write business data [same transaction]
    H-->>I: Handler completed
    I-->>TX: Return
    TX->>TX: COMMIT (inbox claim + business data atomic)
    Note over T,DB: Later, transport redelivers the same message
    T->>TX: Deliver message (MessageId: abc-123)
    TX->>TX: BEGIN TRANSACTION
    TX->>I: Pass to inbox
    I->>DB: TryClaimAsync("abc-123", "OrderPlacedHandler") [inside transaction]
    DB-->>I: false (already claimed)
    I-->>TX: Skip (message not processed again)
    TX->>TX: COMMIT (no-op)
```

In this example, the inbox writes its claim in the same database transaction as the handler's changes. If the process crashes before the commit, the database rolls back both. The next delivery can then run the handler again.

## Order in the consumer pipeline

Mocha runs middleware in registration order. On the handler's `DbContext`, [call `UseTransaction()` before `UsePostgresInbox()`](#set-up-the-postgres-inbox) so the transaction includes the claim. The first `UsePostgresInbox()` call selects the inbox context.

Mocha throws `InvalidOperationException` at startup in two cases:

- **The inbox comes before its own transaction.** If the error says `'UsePostgresInbox()' is called before 'UseTransaction()'`, call `UseTransaction()` first on the named context.
- **Another context's `UseTransaction()` comes before the inbox, with no earlier `UseTransaction()` on the inbox context.** The first transaction commits last. The error says the inbox `would record a message before that transaction commits`. If the commit fails, the inbox entry survives and the next delivery is skipped. Move the other context's `UseTransaction()` after `UsePostgresInbox()` or after the inbox context's `UseTransaction()`.

The check recognizes only `UseTransaction()`. If custom middleware starts the inbox transaction, register that middleware first, then `UsePostgresInbox()`, then the other context's `UseTransaction()`.

The check cannot detect that two contexts share a connection. If only the other context opens a transaction, put `UsePostgresInbox()` before its `UseTransaction()` even on a shared connection. The inbox then records the message after the handler.

If a custom unit of work saves or commits after `next`, register it after `UsePostgresInbox()`. That way, a failed save prevents the inbox from recording the message.

## When the inbox claims and when it records

The inbox claims a message before the handler runs when a transaction of its `DbContext` is active:

- an EF Core transaction, for example from `UseTransaction()`,
- a transaction that the context is enlisted in with `Database.EnlistTransaction`,
- a `TransactionScope` that the connection has joined, or joins when the inbox opens it. A connection with `Enlist=false` does not join.
- a transaction of the connection itself, for example a raw `NpgsqlTransaction`.

If the connection is already open and not in a transaction, the inbox needs one round trip to the database to find that out.

Otherwise the inbox checks for a record, runs the handler, and records the message after the handler succeeded. This applies when:

- no transaction is active,
- only another `DbContext` opens a transaction, after the inbox checks for a record. The inbox records the message after that context commits.
- the connection has not joined the `TransactionScope`, for example because it was opened before the scope or has `Enlist=false`.

Custom middleware registered after `UsePostgresInbox()` runs too late to start a transaction for the claim. If that middleware opens the only transaction on the inbox context, the inbox records the message after the handler succeeds. Two simultaneous deliveries can both reach the handler before the inbox records either one.

It skips messages that were recorded, but a handler can run twice for the same message when:

- the process crashes before the message is recorded,
- the inbox cannot record the message, or cannot check for its record,
- two deliveries of the message run at the same time.

A failed record is logged, and the message is completed, when the connection is in no transaction and no `TransactionScope` is active. A `TransactionScope` does not count for a connection with `Enlist=false`. In every other case a failed record fails the message, so that the transaction rolls back. All records of one delivery share a time limit of 30 seconds.

A transaction that surrounds several attempts of a message keeps the claim of a failed attempt, so the next attempt finds the claim, skips the handler, and completes the message. This applies to every kind of transaction. Begin the transaction inside the attempt:

- Register the middleware that begins it with `UseConsume`, and do not insert it before `ConsumerMiddlewares.Retry`.
- Register a custom retry middleware before `UseTransaction()` and `UsePostgresInbox()`.

A batch handler receives only the messages of a batch that are not recorded yet. A message ID that occurs several times in a batch is passed once, and messages without an ID are always passed. The handler does not run when no message is left.

## Custom inbox

A custom `IMessageInbox` claims a message before the handler runs, unless its `IsClaimTransactionalAsync` method returns `false`. Return `false` when a claim made at that moment does not commit or roll back with the handler's changes. The middleware then calls `RecordAsync` after the handler succeeded, and an exception from it fails the message. Catch a failure in `RecordAsync` only when the record ran outside any transaction.

Messages without a `MessageId` pass through the inbox without deduplication - there is no identifier to check against.

See [Idempotent Consumer](https://microservices.io/patterns/communication-style/idempotent-consumer.html) for the canonical description of this pattern.

## Set up the Postgres inbox

**1. Add the NuGet packages.**

```shell
dotnet add package Mocha.EntityFrameworkCore
dotnet add package Mocha.EntityFrameworkCore.Postgres
```

These are the same packages used by the outbox. If you already have them installed for the outbox, skip this step.

**2. Add the `InboxMessage` entity to your DbContext.**

```csharp
using Microsoft.EntityFrameworkCore;
using Mocha.Inbox;

public class AppDbContext : DbContext
{
    public DbSet<InboxMessage> InboxMessages { get; set; }

    // Your existing DbSets
    public DbSet<Order> Orders { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddPostgresInbox();
    }
}
```

`InboxMessage` has four columns: `MessageId` (string), `ConsumerType` (string, the handler type name), `MessageType` (string, nullable, for diagnostics), and `ProcessedAt` (DateTime, defaults to `NOW()`). The primary key is the composite `(MessageId, ConsumerType)`, enabling per-handler deduplication when a message is routed to multiple consumers.

**3. Register the inbox middleware.**

```csharp
builder.Services
    .AddMessageBus()
    .AddEventHandler<OrderPlacedHandler>()
    .AddEntityFramework<AppDbContext>(p =>
    {
        p.UseTransaction();
        p.UsePostgresInbox();
    })
    .AddRabbitMQ();
```

| Call                             | Purpose                                                                                                              |
| -------------------------------- | -------------------------------------------------------------------------------------------------------------------- |
| `AddEntityFramework<TContext>()` | Registers your DbContext with the bus for persistence features.                                                      |
| `UsePostgresInbox()`             | Registers the Postgres inbox, background cleanup worker, and `IMessageInbox`. Inserts the inbox consumer middleware. |
| `UseTransaction()`               | Wraps each consumer invocation in a database transaction (commit on success, rollback on failure).                   |

**4. Combine outbox and inbox for full exactly-once processing.**

When you use both together, the outbox guarantees delivery and the inbox guarantees deduplication:

```csharp
builder.Services
    .AddMessageBus()
    .AddEventHandler<OrderPlacedHandler>()
    .AddEntityFramework<AppDbContext>(p =>
    {
        p.UsePostgresOutbox();
        p.UseTransaction();
        p.UsePostgresInbox();
    })
    .AddRabbitMQ();
```

With this configuration, the inbox record and your business data are committed in the same database transaction. If the transaction rolls back, the inbox entry is not persisted and the message can be reprocessed on the next delivery attempt.

## Configure inbox retention

The inbox stores a record for every processed message. A background worker (`MessageBusInboxWorker`) periodically cleans up old records to prevent unbounded table growth.

```csharp
builder.Services
    .AddMessageBus()
    .AddEventHandler<OrderPlacedHandler>()
    .AddEntityFramework<AppDbContext>(p =>
    {
        p.UseTransaction();
        p.UsePostgresInbox(opts =>
        {
            opts.RetentionPeriod = TimeSpan.FromDays(14);
            opts.CleanupInterval = TimeSpan.FromMinutes(30);
        });
    })
    .AddRabbitMQ();
```

| Option            | Default | Description                                                                                              |
| ----------------- | ------- | -------------------------------------------------------------------------------------------------------- |
| `RetentionPeriod` | 7 days  | How long processed message records are kept. Messages older than this are deleted by the cleanup worker. |
| `CleanupInterval` | 1 hour  | How often the background worker runs the cleanup sweep.                                                  |

Set `RetentionPeriod` long enough to cover the maximum redelivery window of your transport. If your transport can redeliver messages up to 3 days after initial delivery, a 7-day retention period provides a comfortable safety margin.

The cleanup worker deletes expired rows in batches to avoid long-running locks on the inbox table.

## Skip the inbox for specific messages

Some messages do not need deduplication - internal system events, heartbeats, or messages from transports that guarantee exactly-once delivery natively. The inbox middleware checks for an `InboxMiddlewareFeature` on the consume context. Messages with `SkipInbox = true` pass straight through without an inbox lookup.

Set the feature from a custom consumer middleware that runs before the inbox:

```csharp
builder.Services
    .AddMessageBus()
    .UseConsume(
        new ConsumerMiddlewareConfiguration(
            static (_, next) => ctx =>
            {
                var feature = ctx.Features.GetOrSet<InboxMiddlewareFeature>();
                feature.SkipInbox = true;
                return next(ctx);
            },
            "SkipInboxCheck"),
        before: InboxConsumerMiddlewares.Inbox.Key)
    .AddEventHandler<OrderPlacedHandler>()
    .AddEntityFramework<AppDbContext>(p =>
    {
        p.UseTransaction();
        p.UsePostgresInbox();
    })
    .AddRabbitMQ();
```

`#!csharp UseConsume(..., before: InboxConsumerMiddlewares.Inbox.Key)` inserts your middleware immediately before the inbox middleware in the consumer pipeline. The `InboxMiddlewareFeature` is a pooled feature that resets automatically between messages.

## How the inbox cleanup worker works

The inbox cleanup worker is a background hosted service (`IHostedService`). It runs in a continuous loop: wait for `CleanupInterval`, then delete all inbox records where `ProcessedAt` is older than `RetentionPeriod`. Deletions happen in batches to minimize lock contention. The worker logs at `Information` level when records are deleted and at `Error` level if cleanup fails.

# Next steps

Your messaging pipeline now handles exceptions per-type with retry and redelivery policies, limits concurrency, breaks circuits on repeated failures, guarantees delivery through the outbox, and deduplicates messages through the inbox. To monitor your messaging system, see [Observability](./observability.md).

- [**Exception Policies**](./exception-policies.md) - Configure per-exception handling with composable retry, redelivery, and terminal actions.
- [**Handlers and Consumers**](./handlers-and-consumers.md) - Configure per-consumer exception policy overrides and understand handler exception behavior.
- [**Scheduling**](./scheduling.md) - Configure the scheduling infrastructure that redelivery uses for delayed message delivery.
- [**Middleware and Pipelines**](./middleware-and-pipelines.md) - Write custom middleware, control pipeline ordering, and understand the three pipeline stages.
- [**Sagas**](./sagas.md) - Coordinate multi-step workflows with state machine sagas that use compensation when steps fail.
- [**Observability**](./observability.md) - Trace message flows across services and monitor pipeline health with OpenTelemetry.

> **Runnable examples:** [OutboxInbox](https://github.com/ChilliCream/graphql-platform/tree/main/src/Mocha/src/Examples/Reliability/OutboxInbox), [CircuitBreaker](https://github.com/ChilliCream/graphql-platform/tree/main/src/Mocha/src/Examples/Reliability/CircuitBreaker)
>
> **Full demo:** All three Demo services ([Catalog](https://github.com/ChilliCream/graphql-platform/tree/main/src/Mocha/examples/Demo/Demo.Catalog), [Billing](https://github.com/ChilliCream/graphql-platform/tree/main/src/Mocha/examples/Demo/Demo.Billing), [Shipping](https://github.com/ChilliCream/graphql-platform/tree/main/src/Mocha/examples/Demo/Demo.Shipping)) use the PostgreSQL transactional outbox and inbox with `UseTransaction()` and `UseResilience()` for reliable, exactly-once message processing.
