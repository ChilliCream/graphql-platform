---
title: "Hosting"
description: "Add message bus health checks to ASP.NET Core with the Mocha.Hosting package, and run a host in dispatch-only mode with the Mocha package so it does not consume messages."
---

The `Mocha.Hosting` package provides ASP.NET Core integrations for the message bus: health checks that verify end-to-end connectivity through serialization, transport, routing, and handler execution. Dispatch-only mode is part of the core `Mocha` package.

```shell
dotnet add package Mocha.Hosting
```

# Health checks

Mocha integrates with [ASP.NET Core health checks](https://learn.microsoft.com/aspnet/core/host-and-monitor/health-checks). The check reads the local transport reports, then sends a `HealthRequest` through the bus and waits for a `HealthResponse`. This tests serialization, transport, routing and handler execution.

## Register the health check handler

On a bus with a queue transport, call `.AddHealthCheck()` to register the built-in `HealthRequestHandler`. This handler responds to `HealthRequest` messages with an `"OK"` response.

```csharp
using Mocha;
using Mocha.Hosting;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddMessageBus()
    .AddHealthCheck() // Registers the HealthRequestHandler
    .AddMyApp()       // source-generated handler registration
    .AddRabbitMQ();
```

On a Kafka-only bus, skip the handler registration. A request handler cannot bind to a stream and would prevent startup. Register only the ASP.NET Core check below. When the bus has transports but none has a reply endpoint, the check uses the transport reports alone unless you set an explicit health request destination.

## Add the health check to ASP.NET Core

Use the `AddMessageBus()` extension on `IHealthChecksBuilder` to register the bus check:

```csharp
builder.Services
    .AddHealthChecks()
    .AddMessageBus();
```

Then map the health check endpoint:

```csharp
var app = builder.Build();

app.MapHealthChecks("/health");

app.Run();
```

A `GET /health` request includes the message bus status. The check fails if any local transport is unhealthy or a health request was sent and the bus did not answer within the timeout. The `Data` of the health check entry lists each unhealthy transport by name with its reason. RabbitMQ transport health includes broker connectivity, a connection that the broker blocks during a memory or disk alarm, consumer attachment, and capacity occupied by canceled handlers that have not exited. Normally busy handlers do not make the transport unhealthy.

A RabbitMQ receive endpoint is unhealthy from the moment it loses its channel until it consumes again, which includes the short time of every reconnect. A readiness probe with a failure threshold of 1 fails during that time. Use a failure threshold of 2 or more.

Kafka reports fatal producer failures, problems starting a consumer or joining a group, and failures to resolve a position, read a partition or write a dead-letter copy. It also reports a position beyond the end of a partition or a previous handler that still holds the partition after cancellation.

The check allows 60 seconds for a blocked record, failing commits, stalled polling, an unknown partition end or a reader that makes no progress despite unread records. In the result's `Data`, look under `{transport}/{topic}/{group}` for commit, polling and group errors. Problems specific to a partition appear under `{transport}/{topic}/{group}/{partition}`. See [Kafka health checks and alerts](./transports/kafka.md#set-up-health-checks-and-alerts) before using this check for readiness.

## Configure the health check

`AddMessageBus()` takes optional parameters:

| Parameter       | Default        | Description                                                               |
| --------------- | -------------- | ------------------------------------------------------------------------- |
| `endpoint`      | `null`         | Destination of the health request. `null` uses the bus's default routing. |
| `name`          | `"MessageBus"` | Name of the health check entry.                                           |
| `failureStatus` | `Unhealthy`    | Status reported when the check fails.                                     |
| `tags`          | `["ready"]`    | Tags of the health check.                                                 |
| `timeout`       | 10 seconds     | Time within which the bus must answer the health request.                 |

```csharp
builder.Services
    .AddHealthChecks()
    .AddMessageBus(
        name: "orders-bus",
        failureStatus: HealthStatus.Degraded,
        tags: ["ready", "messaging"],
        timeout: TimeSpan.FromSeconds(5));
```

The health request expires after the timeout. A request that was not handled by then is dropped when it is received.

## Target a specific endpoint

By default the health check uses the bus's default routing to deliver the `HealthRequest`. To target a specific endpoint (useful when you have multiple transports or want to verify a particular service), pass a URI:

```csharp
builder.Services
    .AddHealthChecks()
    .AddMessageBus(new Uri("queue://my-service-health"));
```

The endpoint URI selects the destination of the health request. Every local transport must still be healthy.

## Readiness and liveness

The message bus check has the `"ready"` tag unless you pass other `tags`. Use separate, explicitly filtered endpoints for readiness and liveness:

```csharp
app.MapHealthChecks("/health/ready", new()
{
    Predicate = check => check.Tags.Contains("ready")
});

app.MapHealthChecks("/health/live", new()
{
    Predicate = check => check.Tags.Contains("live")
});
```

The liveness endpoint runs only checks registered with the `"live"` tag. With none registered, it returns healthy while the application can serve the request. Broker outages and consumer recovery affect readiness without failing liveness. An unfiltered health endpoint includes the bus check and must not be used as a process liveness probe.

# Dispatch-only hosts

A dispatch-only host can send and publish messages and receive the replies to its own requests. Other messaging libraries call this a send-only endpoint. It does not consume from the queues it declares, so it does not compete with other instances of the service for their messages. This suits a command-line tool built on a service's host configuration.

Set the mode while configuring the message bus:

```csharp
using Mocha;

builder.Services
    .AddMessageBus()
    .RuntimeMode(MessagingRuntimeMode.DispatchOnly);
```

To choose the mode from a condition, evaluate it while configuring services:

```csharp
var mode = args.Contains("--run-command")
    ? MessagingRuntimeMode.DispatchOnly
    : MessagingRuntimeMode.DispatchAndReceive;

builder.Services
    .AddMessageBus()
    .RuntimeMode(mode);
```

In `DispatchOnly` mode:

- Reply receive endpoints start, so `RequestAsync` completes. This includes a reply endpoint declared on a shared queue name.
- All other receive endpoints stay stopped.
- The outbox and scheduler background workers keep running.
- The host still declares its topology on the broker.
- The transport health check does not report the stopped receive endpoints as unhealthy.
- The bus health check from `Mocha.Hosting` sends a `HealthRequest` that a consuming instance must answer. On a dispatch-only host the response comes from another instance, or the check times out when no instance consumes the request. Do not map it on dispatch-only hosts.

The mode is fixed when the message bus is built. The default is `DispatchAndReceive`.

The mode set on the message bus applies to every transport. A transport can set its own mode, which takes precedence:

```csharp
builder.Services
    .AddMessageBus()
    .RuntimeMode(MessagingRuntimeMode.DispatchOnly)
    .AddRabbitMQ(t => t.ModifyOptions(o => o.RuntimeMode = MessagingRuntimeMode.DispatchAndReceive));
```

# Next steps

- [Observability](./observability.md) - Add OpenTelemetry tracing and metrics to the bus.
- [Reliability](./reliability.md) - Configure outbox, inbox, and circuit breakers.
- [Transports](./transports/index.md) - Configure RabbitMQ, InMemory, and multi-transport setups.
