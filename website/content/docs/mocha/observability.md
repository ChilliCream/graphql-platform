---
title: "Observability"
description: "Instrument Mocha with OpenTelemetry for distributed tracing, metrics, and logging across dispatch, receive, and consumer pipelines."
---

Mocha integrates with OpenTelemetry to give you distributed traces, metrics, and structured logging across every stage of the messaging pipeline. When a message is dispatched, received, or consumed, Mocha emits spans and metrics that let you trace message flows end-to-end across services, measure throughput, and diagnose failures.

Tracing and metrics are opt-in through `.AddInstrumentation()`. Operational logs use `ILogger` independently of instrumentation.

# Enable tracing and metrics

## Register instrumentation

```csharp
using Mocha;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddMessageBus()
    .AddInstrumentation() // Enables OpenTelemetry traces and metrics
    .AddEventHandler<OrderPlacedEventHandler>()
    .AddRabbitMQ();
```

`.AddInstrumentation()` registers Mocha's built-in diagnostic event listener as a singleton `IMessagingDiagnosticEventListener`. This listener creates `Activity` spans for dispatch, receive, and consume operations, and records metrics via the `Mocha` meter.

## Subscribe to Mocha spans and metrics

The .NET OpenTelemetry SDK only collects spans from activity sources you explicitly subscribe to. Install the `Mocha.OpenTelemetry` package:

```shell
dotnet add package Mocha.OpenTelemetry
```

Call `AddMochaInstrumentation()` on the OpenTelemetry builder to subscribe to bus and mediator spans and to bus metrics:

```csharp
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

builder.Services
    .AddOpenTelemetry()
    .AddMochaInstrumentation()
    .WithTracing(tracing => tracing
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation())
    .WithMetrics(metrics => metrics.AddAspNetCoreInstrumentation());
```

The helper does not register the bus or mediator or configure an exporter. Keep `AddInstrumentation()` on each Mocha runtime you use. Bus apps need a direct reference to `Mocha` or a transport package, since `Mocha.OpenTelemetry` no longer includes the bus runtime.

To subscribe only to bus spans or only to bus metrics, call `AddMochaInstrumentation()` on the tracing or metrics builder instead.

> [!NOTE]
> Mocha follows the [OpenTelemetry messaging semantic conventions](https://opentelemetry.io/docs/specs/semconv/messaging/messaging-spans/), which are currently in development status. Attribute names may change in future OTel releases.

# What you will see

After publishing a message, open your tracing backend (Aspire Dashboard, Jaeger, or an OTLP collector). Look for three kinds of spans:

1. **`publish {destination}`** - Created by the dispatch pipeline when the message is sent. This span belongs to the publishing service. When the outbox or scheduling stores the message, the span is created when the message is stored. For `dbContext.Outbox(bus)` that is when `PublishAsync` or `SendAsync` runs, also when the context is never saved or its transaction rolls back.
2. **`receive {endpoint}`** - Created by the receive pipeline when the message arrives at an endpoint. This span belongs to the consuming service and links back to the publish span.
3. **`consume {handler}`** - Covers the handler's work on a single message or a batch.

When the outbox or the scheduler delivers a stored message, it records an `outbox send` or `scheduler send` span as a child of the stored trace context. The span is marked as an error and carries the exception when the delivery fails.

In the Aspire Dashboard, follow a single message from `publish` to `receive`. For a handler that processes one message at a time, `consume` is a child of `receive`.

For a batch handler on a queue or a stream, one `consume` span covers the whole batch. It starts a separate trace and links to each message's `receive` span. When Mocha [splits a failed stream batch](./handlers-and-consumers.md#when-a-batch-fails), look for the error on that `consume` span. The individual `receive` spans are not marked as failed.

## Monitor stream endpoints

On a [Kafka stream](./transports/kafka.md), the receive span identifies the record with `messaging.consumer.group.name`, `messaging.destination.partition.id` and `messaging.kafka.offset`. Use these tags with the topic name to find the same record in the logs.

The `Mocha` meter reports these metrics with `messaging.system`, `messaging.destination.name`, `messaging.consumer.group.name` and `messaging.destination.partition.id`. Only the instance that owns a partition reports its gauges.

| Metric                                    | Kind    | Meaning                                                                                                 |
| ----------------------------------------- | ------- | ------------------------------------------------------------------------------------------------------- |
| `messaging.stream.lag`                    | Gauge   | Distance in offsets from the group's position to the end of the partition. Absent until both are known. |
| `messaging.stream.partition.blocked`      | Gauge   | `1` while a failed record holds up the partition, otherwise `0`.                                        |
| `messaging.stream.oldest_unfinished.age`  | Gauge   | Seconds since the first unfinished record's timestamp. Absent without a record or timestamp.            |
| `messaging.stream.passed_over.messages`   | Counter | Records with no matching handler, including unhandled tombstones, and null values without a key.        |
| `messaging.stream.dead_lettered.messages` | Counter | Dead-letter copies confirmed by Kafka.                                                                  |

If lag grows, check [how to recover a blocked partition](./transports/kafka.md#recover-a-blocked-partition). If the partition is not blocked but the oldest unfinished record keeps getting older, check whether a [batch](./handlers-and-consumers.md#read-a-kafka-partition-in-batches) is waiting to fill. A long `BatchTimeout` can increase the age even before the handler starts. Otherwise, look for a handler that never returns.

# How trace context propagates

When the dispatch instrumentation middleware runs, it writes the current `Activity`'s trace context into the outgoing message headers using the [W3C Trace Context](https://www.w3.org/TR/trace-context/) standard (`traceparent` and `tracestate`). The receive instrumentation middleware on the other side reads those headers and restores the parent context, linking the two spans into a single trace. This is the same propagation format used by ASP.NET Core, HttpClient, and the broader OpenTelemetry ecosystem, so Mocha traces connect seamlessly with spans from other frameworks.

```mermaid
sequenceDiagram
    participant A as Service A
    participant Broker as RabbitMQ
    participant B as Service B

    A->>A: dispatch span (Producer)
    Note over A: Writes traceparent, tracestate to headers
    A->>Broker: Message + W3C trace headers
    Broker->>B: Deliver message
    B->>B: receive span (Client, linked to parent)
    B->>B: consume span (Consumer)
```

Tracing and metrics are injected by middleware in all three pipelines: `DispatchInstrumentation`, `ReceiveInstrumentation`, and `ConsumerInstrumentation`. See [Middleware and Pipelines](./middleware-and-pipelines.md) for how these fit into the pipeline architecture and how to reorder or replace them.

# How to implement a custom diagnostic event listener

To collect custom telemetry or integrate with a non-OpenTelemetry backend, derive from `MessagingDiagnosticEventListener` and override the events you need, or implement `IMessagingDiagnosticEventListener` directly. `Dispatch`, `Receive`, and `Consume` are called at the start of their pipeline stage and return an `IDisposable` that the pipeline disposes when the operation completes. This pattern lets you measure duration, track in-flight operations, and clean up resources. `DispatchError`, `ReceiveError`, and `ConsumeError` are called when the stage throws.

```csharp
using Mocha;
using Mocha.Middlewares;

public sealed class CustomDiagnosticListener : MessagingDiagnosticEventListener
{
    public override IDisposable Dispatch(IDispatchContext context)
    {
        var startTime = DateTimeOffset.UtcNow;
        Console.WriteLine($"Dispatching to {context.DestinationAddress}");

        return new Scope(() =>
        {
            var duration = DateTimeOffset.UtcNow - startTime;
            Console.WriteLine($"Dispatch completed in {duration.TotalMilliseconds}ms");
        });
    }

    public override IDisposable Receive(IReceiveContext context)
    {
        Console.WriteLine($"Receiving from {context.Endpoint.Address}");
        return new Scope(() => Console.WriteLine("Receive completed"));
    }

    public override IDisposable Consume(IConsumeContext context)
    {
        Console.WriteLine($"Consumer processing message {context.MessageId}");
        return new Scope(() => Console.WriteLine("Consumer completed"));
    }

    public override void DispatchError(IDispatchContext context, Exception exception)
        => Console.WriteLine($"Dispatch error: {exception.Message}");

    public override void ReceiveError(IReceiveContext context, Exception exception)
        => Console.WriteLine($"Receive error: {exception.Message}");

    public override void ConsumeError(IConsumeContext context, Exception exception)
        => Console.WriteLine($"Consume error: {exception.Message}");

    private sealed class Scope(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }
}
```

Register your listener on the message bus builder. With `AddInstrumentation()` it runs alongside the built-in listener, and all registered listeners are called in registration order:

```csharp
builder.Services
    .AddMessageBus()
    .AddDiagnosticEventListener<CustomDiagnosticListener>();
```

# Configure with Nitro

Nitro provides a managed telemetry backend for your Mocha services. Add the `ChilliCream.Nitro` and `ChilliCream.Nitro.OpenTelemetry` packages and configure the exporter:

```shell
dotnet add package ChilliCream.Nitro
dotnet add package ChilliCream.Nitro.OpenTelemetry
```

```csharp
using OpenTelemetry;

builder.Services
    .AddNitro()
    .AddOpenTelemetry();

builder.Services
    .AddOpenTelemetry()
    .AddMochaInstrumentation();

builder.Logging.AddOpenTelemetry(logging =>
{
    logging.IncludeFormattedMessage = true;
    logging.IncludeScopes = true;
});
```

Configure credentials through environment variables:

| Variable        | Purpose                                          |
| --------------- | ------------------------------------------------ |
| `NITRO_API_KEY` | Authentication key for the Nitro API             |
| `NITRO_API_ID`  | Your Nitro API identifier                        |
| `NITRO_STAGE`   | Deployment stage (e.g., `production`, `staging`) |

Then register the bus with instrumentation:

```csharp
builder.Services
    .AddMessageBus()
    .AddInstrumentation()
    .AddEventHandler<OrderPlacedEventHandler>()
    .AddRabbitMQ();
```

# Log-trace correlation

When OpenTelemetry is configured with `AddOpenTelemetry().WithLogging()`, your `ILogger` structured log entries automatically include `TraceId` and `SpanId` fields. This means every log line written inside a handler or middleware is automatically correlated to the active span, making it possible to jump from a log entry in your logging backend directly to the corresponding trace.

The Aspire configuration block above already includes `builder.Logging.AddOpenTelemetry(...)`, which enables this behavior. No additional code is needed in your handlers.

Log entries written while a message is received, including the entries of your handlers, also carry the message's `MessageId`, `MessageType`, `CorrelationId`, `ConversationId`, `Endpoint`, and `Transport` in a logger scope.

Keep `IncludeScopes = true` in your OpenTelemetry logging configuration to export Mocha's message and connection correlation fields.

For more detail on .NET distributed tracing concepts and how `Activity` maps to spans, see [.NET Distributed Tracing Concepts](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/distributed-tracing-concepts).

# Next steps

- [Middleware and Pipelines](./middleware-and-pipelines.md) - Understand how `DispatchInstrumentation`, `ReceiveInstrumentation`, and `ConsumerInstrumentation` fit into each pipeline.
- [Reliability](./reliability.md) - Configure fault handling and circuit breakers that work alongside observability.
- [Sagas](./sagas.md) - For long-running workflows that span multiple messages, see Sagas.

> **Runnable example:** [OpenTelemetry](https://github.com/ChilliCream/graphql-platform/tree/main/src/Mocha/src/Examples/Observability/OpenTelemetry)
>
> **Full demo:** [Demo.ServiceDefaults](https://github.com/ChilliCream/graphql-platform/tree/main/src/Mocha/examples/Demo/Demo.ServiceDefaults) shows how to configure OpenTelemetry tracing and metrics for all services in a shared project, including the `"Mocha"` activity source. The [Demo.AppHost](https://github.com/ChilliCream/graphql-platform/tree/main/src/Mocha/examples/Demo/Demo.AppHost) orchestrates everything with .NET Aspire for end-to-end observability.
