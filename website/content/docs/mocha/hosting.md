---
title: "Hosting"
description: "Add message bus health checks to ASP.NET Core with the Mocha.Hosting package, and run a host in send-only mode with the Mocha package so it does not consume messages."
---

The `Mocha.Hosting` package provides ASP.NET Core integrations for the message bus: health checks that verify end-to-end connectivity through serialization, transport, routing, and handler execution. Send-only mode is part of the core `Mocha` package.

```shell
dotnet add package Mocha.Hosting
```

# Health checks

Mocha integrates with the [ASP.NET Core health checks](https://learn.microsoft.com/aspnet/core/host-and-monitor/health-checks) system. The health check sends a `HealthRequest` message through the bus and waits for a `HealthResponse`. This verifies the full pipeline - serialization, transport, routing, and handler execution - not just that the broker is reachable.

## Register the health check handler

On the bus builder, call `.AddHealthCheck()` to register the built-in `HealthRequestHandler`. This handler responds to `HealthRequest` messages with an `"OK"` response.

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

## Add the health check to ASP.NET Core

Use the `AddMessageBus()` extension on `IHealthChecksBuilder` to register a health check that sends a request through the bus and verifies the response:

```csharp
builder.Services
    .AddHealthChecks()
    .AddMessageBus(); // Sends HealthRequest via RequestAsync and checks the reply
```

Then map the health check endpoint:

```csharp
var app = builder.Build();

app.MapHealthChecks("/health");

app.Run();
```

A `GET /health` request includes the message bus status. The check fails if any local transport is unhealthy or the bus does not answer the health request within the timeout. The `Data` of the health check entry lists each unhealthy transport by name with its reason. RabbitMQ transport health includes broker connectivity, a connection that the broker blocks during a memory or disk alarm, consumer attachment, and capacity occupied by canceled handlers that have not exited. Normally busy handlers do not make the transport unhealthy.

A RabbitMQ receive endpoint is unhealthy from the moment it loses its channel until it consumes again, which includes the short time of every reconnect. A readiness probe with a failure threshold of 1 fails during that time. Use a failure threshold of 2 or more.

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

# Send-only hosts

A send-only host can send and publish messages and receive the replies to its own requests. It does not consume from the queues it declares, so it does not compete with other instances of the service for their messages. This suits a command-line tool built on a service's host configuration.

Set the mode on the built host before it starts:

```csharp
using Mocha;

var host = CreateHostBuilder(args).Build();

if (args.Contains("--run-command"))
{
    host.SetMessagingRuntimeMode(MessagingRuntimeMode.SendOnly);
}

await host.RunAsync();
```

Alternatively, set `MessageBusHostOptions.RuntimeMode` while configuring services:

```csharp
builder.Services.Configure<MessageBusHostOptions>(options =>
    options.RuntimeMode = MessagingRuntimeMode.SendOnly);
```

In `SendOnly` mode:

- Reply receive endpoints start, so `RequestAsync` completes. This includes a reply endpoint declared on a shared queue name.
- All other receive endpoints stay stopped.
- The outbox and scheduler background workers keep running.
- The host still declares its topology on the broker.
- The transport health check does not report the stopped receive endpoints as unhealthy.
- The bus health check from `Mocha.Hosting` sends a `HealthRequest` that a consuming instance must answer. On a send-only host the response comes from another instance, or the check times out when no instance consumes the request. Do not map it on send-only hosts.

The runtime reads the mode when the host starts. `SetMessagingRuntimeMode` throws an `InvalidOperationException` once the message bus has started, and changing `MessageBusHostOptions.RuntimeMode` after that has no effect.

# Next steps

- [Observability](./observability.md) - Add OpenTelemetry tracing and metrics to the bus.
- [Reliability](./reliability.md) - Configure outbox, inbox, and circuit breakers.
- [Transports](./transports/index.md) - Configure RabbitMQ, InMemory, and multi-transport setups.
