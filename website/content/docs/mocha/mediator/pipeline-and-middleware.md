---
title: "Pipeline & Middleware"
description: "Add cross-cutting concerns like logging, validation, and transactions to the Mocha Mediator dispatch pipeline with custom middleware."
---

```csharp
internal sealed class LoggingMiddleware(ILogger<LoggingMiddleware> logger)
{
    public async ValueTask InvokeAsync(IMediatorContext context, MediatorDelegate next)
    {
        logger.LogInformation("Handling {MessageType}...", context.MessageType.Name);

        var sw = Stopwatch.StartNew();
        await next(context);
        sw.Stop();

        logger.LogInformation(
            "Handled {MessageType} in {ElapsedMs}ms",
            context.MessageType.Name, sw.ElapsedMilliseconds);
    }

    public static MediatorMiddlewareConfiguration Create()
        => new(
            static (factoryCtx, next) =>
            {
                var logger = factoryCtx.Services.GetRequiredService<ILogger<LoggingMiddleware>>();
                var middleware = new LoggingMiddleware(logger);
                return ctx => middleware.InvokeAsync(ctx, next);
            },
            "Logging");
}
```

That is a middleware. It wraps every command, query, and notification with timing and logging. Register it with `.Use(LoggingMiddleware.Create())` and it runs for every message that passes through the pipeline.

# How the pipeline works

The mediator compiles a middleware pipeline for each registered message type at application startup. Each middleware wraps the next one, forming a [chain of responsibility](https://refactoring.guru/design-patterns/chain-of-responsibility) that terminates at the handler. If you have used [middleware in ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/middleware/), the mental model is the same - this is the [Pipes and Filters](https://www.enterpriseintegrationpatterns.com/patterns/messaging/PipesAndFilters.html) pattern applied to in-process message dispatch.

```text
SendAsync(PlaceOrderCommand)
  -> LoggingMiddleware
      -> ValidationMiddleware
          -> TransactionMiddleware
              -> PlaceOrderCommandHandler
          <- commit / rollback
      <- throw on invalid
  <- log elapsed time
```

The pipeline is built from two delegate types:

```csharp
// The terminal pipeline delegate - each step in the chain has this shape
public delegate ValueTask MediatorDelegate(IMediatorContext context);

// The factory that creates a middleware - runs once per message type at startup
public delegate MediatorDelegate MediatorMiddleware(
    MediatorMiddlewareFactoryContext context,
    MediatorDelegate next);
```

At startup, the mediator iterates every registered middleware in reverse order. Each factory receives the `next` delegate and returns a new delegate that wraps it. The result is a single compiled `MediatorDelegate` per message type. At runtime, dispatch is a direct delegate invocation - no reflection, no generic resolution.

```mermaid
graph LR
    A[SendAsync] --> B[Middleware 1]
    B --> C[Middleware 2]
    C --> D[Middleware N]
    D --> E[Handler]
    E -.-> D
    D -.-> C
    C -.-> B
    B -.-> A
```

# Write a middleware

A middleware is a class with an `InvokeAsync(IMediatorContext, MediatorDelegate)` method and a static `Create()` method that returns a `MediatorMiddlewareConfiguration`. The configuration holds two things: a factory delegate and an optional string key used for [positioning](#middleware-positioning).

The factory delegate receives two arguments:

| Argument                           | Available at           | Purpose                                                                             |
| ---------------------------------- | ---------------------- | ----------------------------------------------------------------------------------- |
| `MediatorMiddlewareFactoryContext` | Startup (compile time) | Resolve singleton services, inspect message/response types, opt out of the pipeline |
| `MediatorDelegate next`            | Startup (compile time) | The next middleware or handler in the chain                                         |

The factory returns a `MediatorDelegate` - the runtime function that receives `IMediatorContext` for each dispatch. By convention, that runtime delegate forwards to an `InvokeAsync` method on a small middleware class so the dispatch logic reads top-to-bottom.

Here is a minimal timing middleware:

```csharp
internal sealed class TimingMiddleware(ILogger<TimingMiddleware> logger)
{
    public async ValueTask InvokeAsync(IMediatorContext context, MediatorDelegate next)
    {
        var sw = Stopwatch.StartNew();

        await next(context); // call the next middleware or handler

        sw.Stop();
        logger.LogInformation(
            "{MessageType} handled in {ElapsedMs}ms",
            context.MessageType.Name,
            sw.ElapsedMilliseconds);
    }

    public static MediatorMiddlewareConfiguration Create()
        => new(
            static (factoryCtx, next) =>
            {
                // 1. Resolve services once at startup (not per request)
                var logger = factoryCtx.Services.GetRequiredService<ILogger<TimingMiddleware>>();

                // 2. Build the middleware instance once
                var middleware = new TimingMiddleware(logger);

                // 3. Return the runtime delegate
                return ctx => middleware.InvokeAsync(ctx, next);
            },
            "Timing"); // 4. Key for positioning
}
```

Register it on the mediator builder:

```csharp
builder.Services
    .AddMediator()
    .AddCatalog()   // source-generated handler registration
    .Use(TimingMiddleware.Create());
```

The `IMediatorContext` available at runtime provides everything you need during dispatch:

| Property            | Type                 | Description                                                                 |
| ------------------- | -------------------- | --------------------------------------------------------------------------- |
| `Message`           | `object`             | The message instance being dispatched                                       |
| `MessageType`       | `Type`               | Runtime type of the message                                                 |
| `ResponseType`      | `Type`               | Expected response type (`typeof(void)` for void commands and notifications) |
| `Result`            | `object?`            | The handler's return value, readable by middleware after calling `next`     |
| `Services`          | `IServiceProvider`   | Scoped service provider for the current request                             |
| `CancellationToken` | `CancellationToken`  | Cancellation token for the operation                                        |
| `Features`          | `IFeatureCollection` | Per-request feature collection for sharing state between middleware         |
| `Runtime`           | `IMediatorRuntime`   | The mediator runtime that owns this context                                 |

## Short-circuiting

To prevent the handler from executing, return from `InvokeAsync` without calling `next`:

```csharp
public async ValueTask InvokeAsync(IMediatorContext context, MediatorDelegate next)
{
    if (context.Message is PlaceOrderCommand { Quantity: <= 0 })
    {
        throw new ArgumentException("Quantity must be greater than zero.");
    }

    await next(context); // only reached if validation passes
}
```

## Exception handling

Wrap `next` in a try/catch to handle exceptions:

```csharp
internal sealed class ExceptionHandlingMiddleware(ILogger<ExceptionHandlingMiddleware> logger)
{
    public async ValueTask InvokeAsync(IMediatorContext context, MediatorDelegate next)
    {
        try
        {
            await next(context);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error handling {MessageType}", context.MessageType.Name);
            throw; // re-throw or set context.Result to recover
        }
    }

    public static MediatorMiddlewareConfiguration Create()
        => new(
            static (factoryCtx, next) =>
            {
                var logger = factoryCtx.Services.GetRequiredService<ILogger<ExceptionHandlingMiddleware>>();
                var middleware = new ExceptionHandlingMiddleware(logger);
                return ctx => middleware.InvokeAsync(ctx, next);
            },
            "ExceptionHandling");
}
```

To recover from an exception instead of re-throwing, set `context.Result` to a fallback value and return normally.

# Compile-time filtering

The `MediatorMiddlewareFactoryContext` is available during pipeline compilation - before your application handles its first request. Use it to exclude your middleware from pipelines where it does not apply.

To opt out, return `next` directly from the factory. The middleware is not included in that pipeline at all - zero runtime cost, no delegate wrapper, no type check on every dispatch.

```csharp
internal sealed class TransactionMiddleware
{
    public async ValueTask InvokeAsync(IMediatorContext context, MediatorDelegate next)
    {
        // Resolve DbContext from the scoped service provider so each dispatch gets its own
        var db = context.Services.GetRequiredService<AppDbContext>();

        await using var tx = await db.Database.BeginTransactionAsync(context.CancellationToken);
        try
        {
            await next(context);
            await tx.CommitAsync(context.CancellationToken);
        }
        catch
        {
            await tx.RollbackAsync(context.CancellationToken);
            throw;
        }
    }

    public static MediatorMiddlewareConfiguration Create()
        => new(
            static (factoryCtx, next) =>
            {
                // Skip notifications and queries at compile time - they don't need transactions
                if (factoryCtx.IsNotification() || factoryCtx.IsQuery())
                {
                    return next; // not included in this pipeline
                }

                var middleware = new TransactionMiddleware();
                return ctx => middleware.InvokeAsync(ctx, next);
            },
            "Transaction");
}
```

Notice that `DbContext` is scoped, so it must be resolved per dispatch from `context.Services` inside `InvokeAsync` - **not** from `factoryCtx.Services` in the factory, which would capture a single startup-scope instance and share it across every message.

## Message kind checks

| Method                    | Returns true when                             |
| ------------------------- | --------------------------------------------- |
| `IsCommand()`             | Void command (`ICommand`)                     |
| `IsCommandWithResponse()` | Command with response (`ICommand<TResponse>`) |
| `IsQuery()`               | Query (`IQuery<TResponse>`)                   |
| `IsNotification()`        | Notification (`INotification`)                |

## Type assignability checks

| Method                         | Returns true when                                                              |
| ------------------------------ | ------------------------------------------------------------------------------ |
| `IsMessageAssignableTo<T>()`   | Message type is assignable to `T`                                              |
| `IsMessageAssignableTo(Type)`  | Message type is assignable to the given type                                   |
| `IsResponseAssignableTo<T>()`  | Response type is assignable to `T` (false for void commands and notifications) |
| `IsResponseAssignableTo(Type)` | Response type is assignable to the given type                                  |

Use `IsMessageAssignableTo` to scope a middleware to a specific message or base type. Once the factory has filtered, `InvokeAsync` can cast directly without re-checking:

```csharp
internal sealed class PlaceOrderValidationMiddleware
{
    public async ValueTask InvokeAsync(IMediatorContext context, MediatorDelegate next)
    {
        // Safe cast - the factory's compile-time filter guarantees the message type
        var order = (PlaceOrderCommand)context.Message;

        if (order.Quantity <= 0)
        {
            throw new ArgumentException("Quantity must be greater than zero.");
        }

        await next(context);
    }

    public static MediatorMiddlewareConfiguration Create()
        => new(
            static (factoryCtx, next) =>
            {
                // Only compile this middleware into the PlaceOrderCommand pipeline.
                // Every other pipeline gets `next` directly - no wrapper, no per-dispatch type check.
                if (!factoryCtx.IsMessageAssignableTo<PlaceOrderCommand>())
                {
                    return next;
                }

                var middleware = new PlaceOrderValidationMiddleware();
                return ctx => middleware.InvokeAsync(ctx, next);
            },
            "Validation");
}
```

Use `IsResponseAssignableTo` to filter by response type:

```csharp
// Only audit pipelines that return OrderResult
if (!factoryCtx.IsResponseAssignableTo<OrderResult>())
{
    return next;
}
```

## When to use compile-time vs. runtime checks

Use **compile-time filtering** (`MediatorMiddlewareFactoryContext`) when:

- You know at registration time which message kinds the middleware applies to
- You want zero overhead for pipelines that do not need the middleware
- You are filtering by message kind, response type, or base class

Use **runtime checks** (`IMediatorContext`) when:

- You need to inspect the actual message instance (check a property value)
- The decision depends on runtime state (feature flags, configuration)

Both approaches combine well - filter out entire message kinds at compile time, then do finer-grained checks at runtime for the pipelines that remain.

# Middleware positioning

The `Use` method accepts optional `before` and `after` parameters to control where the middleware sits in the pipeline.

| Call                                    | Behavior                                                  |
| --------------------------------------- | --------------------------------------------------------- |
| `Use(config)`                           | Appends to the end of the middleware list                 |
| `Use(config, before: "Logging")`        | Inserts before the middleware with key `"Logging"`        |
| `Use(config, after: "Instrumentation")` | Inserts after the middleware with key `"Instrumentation"` |

Only one of `before` or `after` can be specified at the same time. If the referenced key is not found, an `InvalidOperationException` is thrown at startup.

```csharp
builder.Services
    .AddMediator()
    .AddCatalog()
    .Use(LoggingMiddleware.Create())                                        // position 1
    .Use(ValidationMiddleware.Create())                                     // position 2
    .Use(ExceptionHandlingMiddleware.Create())                              // position 3
    .Use(SecurityMiddleware.Create(), before: "Logging")                    // before "Logging"
    .Use(CorrelationIdMiddleware.Create(), after: "Logging");               // after "Logging"
```

Resulting order: Security -> Logging -> CorrelationId -> Validation -> ExceptionHandling -> Handler.

The `Key` property on `MediatorMiddlewareConfiguration` is optional. Middleware without a key can still be registered with `Use(config)`, but cannot be referenced by other middleware for relative positioning.

## Built-in middleware keys

| Key                            | Middleware                             | Added by                                                |
| ------------------------------ | -------------------------------------- | ------------------------------------------------------- |
| `"Instrumentation"`            | `MediatorDiagnosticMiddleware`         | Always present (added automatically by `AddMediator()`) |
| `"EntityFrameworkTransaction"` | `EntityFrameworkTransactionMiddleware` | `UseEntityFrameworkTransactions<TContext>()`            |

# Pipeline execution order

Middleware executes in registration order. The first registered middleware becomes the outermost layer - it runs first on the way in and last on the way out.

```text
Registered: [Instrumentation, Logging, Validation, Transaction]

Instrumentation         <- outermost (runs first)
  Logging
    Validation
      Transaction
        Handler         <- innermost
      Transaction returns
    Validation returns
  Logging returns
Instrumentation returns <- runs last on the way out
```

The `Instrumentation` middleware is always present as the first entry because `AddMediator()` adds it automatically. Your middleware registered via `Use()` follows in the order you call it.

# Notification publish modes

When a notification has multiple handlers, the **notification publish mode** controls how they are invoked. Configure it via `MediatorOptions`:

```csharp
builder.Services
    .AddMediator()
    .ConfigureOptions(o => o.NotificationPublishMode = NotificationPublishMode.Sequential)
    .AddCatalog();
```

| Mode         | Behavior                                                       | Default |
| ------------ | -------------------------------------------------------------- | ------- |
| `Sequential` | Invokes handler pipelines one at a time, in registration order | Yes     |
| `Concurrent` | Invokes all handler pipelines concurrently with `Task.WhenAll` | No      |

## Sequential mode (default)

Handlers execute one after another. If a handler throws, subsequent handlers do not execute and the exception propagates to the caller.

This is the right choice when handlers have ordering dependencies or when you want fail-fast behavior.

## Concurrent mode

All handlers execute in parallel. If any handler throws, the remaining handlers still run to completion and all exceptions are collected into an `AggregateException`.

```csharp
builder.Services
    .AddMediator()
    .ConfigureOptions(o => o.NotificationPublishMode = NotificationPublishMode.Concurrent)
    .AddCatalog();
```

> [!WARNING]
> In concurrent mode, all handler pipelines share the same scoped `IServiceProvider`. Scoped services such as `DbContext` are not thread-safe and must not be used concurrently across handlers. If your notification handlers need scoped services, use `Sequential` mode or create a new scope inside each handler.

## Per-handler middleware pipelines

Each notification handler gets its own independently compiled middleware pipeline. When middleware is registered on the mediator, it wraps each notification handler individually - not the notification dispatch as a whole.

```text
PublishAsync(OrderPlacedNotification)
  ├── Pipeline for SendOrderConfirmationEmail:
  │     Instrumentation -> Logging -> SendOrderConfirmationEmail
  │
  └── Pipeline for UpdateAnalyticsDashboard:
        Instrumentation -> Logging -> UpdateAnalyticsDashboard
```

This means middleware like logging or exception handling runs independently around each handler. If middleware around one handler modifies `ctx.Result` or catches an exception, it does not affect the other handler's pipeline.

# Entity Framework Core transactions

The `Mocha.EntityFrameworkCore` package provides middleware that wraps command handlers in a database transaction. Install the package and call `UseEntityFrameworkTransactions`:

```csharp
builder.Services
    .AddMediator()
    .AddCatalog()
    .UseEntityFrameworkTransactions<AppDbContext>();
```

The middleware (key: `"EntityFrameworkTransaction"`):

1. Checks at compile time whether the pipeline is for a command. Queries and notifications are excluded by default - the middleware is not present in their pipelines at all.
2. Begins a database transaction
3. Calls the next middleware or handler
4. Commits the transaction on success
5. Rolls back on any exception or when a failure check rejects the response

Your command handlers are responsible for calling `SaveChangesAsync` to persist their changes. The middleware handles the transaction lifecycle - your handlers do not need to call `BeginTransactionAsync`, `CommitAsync`, or `RollbackAsync`.

## Roll back when a handler returns a failure

Use `AddFailureCheck<TResponse>` on the mediator to roll back a command's transaction when the handler returns a failure instead of throwing. In this example, if `Success` is `false`, the transaction rolls back and `SendAsync` returns the `OrderResult` to the caller.

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore;
using Mocha.Mediator;

var services = new ServiceCollection();
services.AddMediator()
    .AddFailureCheck<OrderResult>(static result => !result.Success)
    .UseEntityFrameworkTransactions<AppDbContext>();

public sealed record OrderResult(bool Success);

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options);
```

The transaction middleware checks the final value of `context.Result` after the inner middleware returns. If inner middleware replaces the handler's response, the replacement counts. By the time outer middleware can change the response, the transaction has already committed or rolled back.

You can register several checks. If any check returns `true`, the transaction rolls back. Otherwise it commits, even if no check matches the response type. A returned failure does not trigger a retry. Exceptions still roll back the transaction and propagate to the caller unless the execution strategy retries the command.

After a rollback, unsaved changes stay in the `DbContext` change tracker, just as they do after an exception. Use a new scope for the next command so it cannot save those changes.

The mediator and the [message bus](../reliability.md#undo-the-changes-of-a-rejected-request) do not share failure checks. Register them separately on each builder.

## Customizing transaction scope

To override which messages get a transaction, provide a `ShouldCreateTransaction` predicate:

```csharp
builder.Services
    .AddMediator()
    .AddCatalog()
    .UseEntityFrameworkTransactions<AppDbContext>(options =>
    {
        options.ShouldCreateTransaction = context =>
        {
            // Wrap everything except this specific query
            return context.MessageType != typeof(GetCachedReportQuery);
        };
    });
```

When `ShouldCreateTransaction` is set, the compile-time elimination for queries and notifications is disabled - the middleware is included in every pipeline and the predicate runs at dispatch time instead.

The `ShouldCreateTransaction` delegate receives the `IMediatorContext`, giving you access to the message type and instance for fine-grained control.

# Instrumentation and observability

The `MediatorDiagnosticMiddleware` (key: `"Instrumentation"`) is always present in the pipeline. By default it uses a no-op listener. To activate OpenTelemetry-compatible tracing, call `AddInstrumentation`:

```csharp
builder.Services
    .AddMediator()
    .AddCatalog()
    .AddInstrumentation();
```

This registers the `ActivityMediatorDiagnosticListener`, which follows the [OpenTelemetry messaging semantic conventions](https://opentelemetry.io/docs/specs/semconv/messaging/messaging-spans/):

- Creates an [`Activity`](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/distributed-tracing-concepts) (OpenTelemetry span) named `"send {MessageTypeName}"` for commands/queries or `"publish {MessageTypeName}"` for notifications
- Tags the span with `messaging.system` = `"mocha.mediator"`, `messaging.operation.name` and `messaging.operation.type` = `"send"` or `"publish"`, and `messaging.message.type` = the message type name
- Sets `ActivityStatusCode.Ok` on success
- On error: adds an `exception` event with `exception.type` and `exception.message` tags, and sets `ActivityStatusCode.Error`

Install `Mocha.OpenTelemetry` to collect mediator spans through OpenTelemetry:

```shell
dotnet add package Mocha.OpenTelemetry
```

Call `AddMochaInstrumentation()` on the OpenTelemetry builder. You can use the same helper in a mediator-only app because it does not register or require the bus. The mediator emits spans, not metrics.

```csharp
using OpenTelemetry;

builder.Services.AddOpenTelemetry()
    .AddMochaInstrumentation();
```

To subscribe only to mediator spans, use `AddMochaMediatorInstrumentation()` on the tracing builder from `Mocha.Mediator.OpenTelemetry`.

## Custom diagnostic event listeners

To add your own instrumentation alongside or instead of the built-in listener, extend `MediatorDiagnosticEventListener`:

```csharp
public sealed class SlowMessageListener : MediatorDiagnosticEventListener
{
    public override IDisposable Execute(
        Type messageType, Type responseType, object message)
    {
        return new TimingScope(messageType);
    }

    public override void ExecutionError(
        Type messageType, Type responseType, object message, Exception exception)
    {
        // log or alert on errors
    }

    private sealed class TimingScope(Type messageType) : IDisposable
    {
        private readonly long _start = Stopwatch.GetTimestamp();

        public void Dispose()
        {
            var elapsed = Stopwatch.GetElapsedTime(_start);
            if (elapsed > TimeSpan.FromSeconds(1))
            {
                Console.WriteLine($"Slow message: {messageType.Name} took {elapsed}");
            }
        }
    }
}
```

Register it:

```csharp
builder.Services
    .AddMediator()
    .AddCatalog()
    .AddDiagnosticEventListener<SlowMessageListener>();
```

Multiple listeners can be registered. They all receive every diagnostic event in registration order.

# Troubleshooting

## Middleware does not run for a specific message type

If your middleware factory returns `next` for that message type (via compile-time filtering), the middleware is excluded from the pipeline entirely. Check your `IsCommand()`, `IsQuery()`, `IsNotification()`, or `IsMessageAssignableTo<T>()` conditions. The filtering runs once at startup, so you will not see any runtime indication that the middleware was skipped.

## Middleware runs in the wrong order

Middleware executes in registration order (first registered = outermost). Use `Use(config, before: "key")` or `Use(config, after: "key")` to control placement relative to other middleware. Check that the middleware you are referencing has a `Key` set in its `MediatorMiddlewareConfiguration`.

## Entity Framework transactions do not wrap queries

This is the default behavior. The `EntityFrameworkTransactionMiddleware` excludes queries and notifications at compile time. To include specific queries, set `ShouldCreateTransaction` in the options. Note that setting this predicate disables compile-time elimination - the middleware will be included in all pipelines and the predicate runs at dispatch time.

## No OpenTelemetry traces appear

The `MediatorDiagnosticMiddleware` is always present, but it uses a no-op listener by default. Call `AddInstrumentation()` on the mediator builder to enable its spans, and `AddMochaInstrumentation()` on the OpenTelemetry builder to collect them. Configure a trace exporter to send the spans to your backend.

## Services resolved in the factory vs. at runtime

Services resolved from `factoryCtx.Services` in the middleware factory are resolved once at startup from the mediator's internal service provider. Use this for singletons like `ILoggerFactory`. To resolve scoped services (like `DbContext`), use `ctx.Services` inside the runtime delegate instead.

## Notification handler throws but other handlers do not run

In `Sequential` mode (the default), the first handler exception stops execution of subsequent handlers. If you need all handlers to run regardless of failures, switch to `Concurrent` mode. In `Concurrent` mode, all handlers run to completion and exceptions are aggregated into an `AggregateException`.

## Scoped service exceptions in concurrent notifications

When using `NotificationPublishMode.Concurrent`, all handler pipelines execute in parallel but share the same scoped `IServiceProvider`. Scoped services like `DbContext` are not thread-safe. You will see race conditions or `ObjectDisposedException` if multiple handlers access the same scoped service concurrently. Switch to `Sequential` mode or create a new `IServiceScope` inside handlers that need their own scoped services.

> **Full demo:** The [Demo application](https://github.com/ChilliCream/graphql-platform/tree/main/src/Mocha/examples/Demo) uses `UseEntityFrameworkTransactions` and `AddInstrumentation` alongside the mediator and message bus in a complete e-commerce system.

# Next steps

- **Mediator overview:** [Overview](./index.md) - messages, handlers, dispatching, and registration.
- **Message bus middleware:** [Middleware & Pipelines](../middleware-and-pipelines.md) - the message bus has its own three-layer pipeline (dispatch, receive, consume) using the same middleware model.
- **Cross service boundaries:** [Messaging Patterns](../messaging-patterns.md) - when your commands need to reach another service, switch to the message bus.
- **Coordinate workflows:** [Sagas](../sagas.md) - orchestrate multi-step processes across services.
