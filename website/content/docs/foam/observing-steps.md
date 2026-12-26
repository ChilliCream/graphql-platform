---
title: "Observing Steps"
description: "Trace Foam steps with OpenTelemetry, or write a listener that logs and times them, without changing your operations."
---

Foam can show you which steps ran, how long each one took and which ones failed. Built-in **tracing** records your steps for OpenTelemetry. A **listener** is a class you write to log or measure steps in your own way.

You set up both where you register Foam, without changing your steps or operations.

Run your steps with the `IStepExecutor` you inject from the service container. An executor created with `new StepExecutor(services)` does not use the tracing and listeners you registered there.

# Trace with OpenTelemetry

Foam can record its steps as spans, where each span represents one timed piece of work within a trace of a request.

The following example connects Foam to OpenTelemetry. It assumes that you have already configured an OpenTelemetry exporter to send traces to your tool.

```csharp
services.AddFoam().AddInstrumentation();

services.AddOpenTelemetry()
    .WithTracing(tracing => tracing.AddSource("ChilliCream.Foam"));
```

`AddInstrumentation` lets Foam create spans for its steps. `AddSource` subscribes OpenTelemetry to the `ChilliCream.Foam` source. Without this subscription, OpenTelemetry does not collect Foam's spans.

## What a trace shows

The span of a step is nested inside the span of the operation that calls it.

The operation `NotifyRename` runs two async steps: `FetchProject`, which loads a project over HTTP, and `SendRenameMail`, which sends an email about the rename. A tracing tool shows one run of this operation roughly like this:

```text wrap
NotifyRename          182 ms
├─ FetchProject        64 ms
└─ SendRenameMail     117 ms
```

The 182 ms for `NotifyRename` already include the time spent in `FetchProject` and `SendRenameMail`.

By default, Foam selects steps that do async work for tracing, along with the operations that contain such a step. Steps without async work are left out because recording a span can cost more than running a short step.

## What a span records

A span also tells you how its step ended:

| The step                    | The span                                                  |
| --------------------------- | --------------------------------------------------------- |
| succeeds                    | Has no error.                                             |
| returns an expected error   | Has the type of the error in `error.type`.                |
| is canceled                 | Has no error.                                             |
| throws for any other reason | Has the status `Error`, with the message and stack trace. |

An expected error does not mark the span as failed, so to find expected errors in a trace, search for the tag `error.type` rather than for spans with the status `Error`.

When Foam knows where an operation calls a step, the span also records the source file and line number of that call.

Foam never records the inputs or the result of a step because they can contain personal data. Exception messages, however, are recorded, so keep personal data out of your exception messages.

## Trace only some steps

A filter decides which steps Foam traces. An async step in a loop over 1,000 items can add up to 1,000 spans of the same step, making the rest of the trace hard to read.

Pass the filter to your existing `AddInstrumentation()` call. If you add a second call instead, Foam keeps the first one and ignores your filter. This example filters by step type to trace only `FetchProject`, the step that loads a project over HTTP:

```csharp
services.AddFoam().AddInstrumentation(
    step => step.Type == typeof(FetchProject));
```

The filter replaces the default selection, so Foam traces `FetchProject` but not the operations that call it.

To leave out a single step and keep the rest of the default selection, use a condition such as `!step.IsSynchronous && step.Type != typeof(SendRenameMail)`. Without the first part of the condition, Foam would also trace steps that do no async work.

# Write a listener

A listener lets you run your own code when a step starts, fails or ends, for example to write a log entry or update a metric.

The `FetchProject` step loads a project over HTTP and returns the expected error `ProjectNotFound` when the project does not exist. The listener below measures how long `FetchProject` takes to run and logs a warning whenever it returns an expected error.

```csharp
public sealed class FetchListener(ILogger<FetchListener> logger)
    : StepListener
{
    public override bool CanHandle(StepInfo step)
        => step.Type == typeof(FetchProject);

    public override IDisposable Execute(StepInfo step)
        => new Timing(step.Name, logger);

    public override void StepError(StepInfo step, Failure failure)
        => logger.LogWarning(
            "{Step} failed: {Error}", step.Name, failure.Type.Name);

    private sealed class Timing(string name, ILogger logger)
        : IDisposable
    {
        private readonly long _start = Stopwatch.GetTimestamp();

        public void Dispose()
            => logger.LogInformation(
                "{Step} took {Time}",
                name,
                Stopwatch.GetElapsedTime(_start));
    }
}
```

The `Execute` method of a listener does not run the step. Foam calls it before the step starts and disposes the object it returns when the step ends, whether it succeeded, failed or was canceled.

## Register the listener

Add `FetchListener` where you register Foam:

```csharp
services.AddFoam().AddDiagnosticEventListener<FetchListener>();
```

When `FetchProject` runs for a project that does not exist, the listener writes the following log entries:

```text wrap
warn: Projects.FetchListener[0]
      FetchProject failed: ProjectNotFound
info: Projects.FetchListener[0]
      FetchProject took 00:00:00.0641870
```

The warning comes first because Foam reports the error before it disposes the object returned by `Execute`. When you retry `FetchProject` with [`Retry`](./errors/retry.md), Foam calls the listener for every attempt, so each attempt is timed and logged separately.

## Methods you can override

Every listener must implement `CanHandle`, but the other methods are optional.

| Method                       | Foam calls it                                                                                                                                                             |
| ---------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `CanHandle`                  | To ask if you want to observe a step. Foam keeps the answer, so decide only from `step`.                                                                                  |
| `Execute`                    | Before the step runs. Foam disposes what you return when the step has ended. Return the inherited `EmptyScope` property if you don't need to run code when the step ends. |
| `StepError` with `Failure`   | When the step returns an expected error.                                                                                                                                  |
| `StepError` with `Exception` | When the step throws, unless it was canceled.                                                                                                                             |
| `StepCanceled`               | When the step is canceled, also by [`Timeout`](./errors/timeout.md).                                                                                                      |

None of these methods reports success, so do not treat a call to `Dispose` as a sign that the step succeeded.

## Rules for a listener

A listener is a singleton that lives as long as the application, so its constructor cannot take scoped services such as a `DbContext`.

Several steps can call the same listener at the same time. Keep the data for each run in the object that `Execute` returns, as `Timing` does with its start time. In a field of the listener, another step could overwrite that data.

A listener must not throw exceptions. Foam does not catch an exception from a listener, so it ends the step as if the step itself had thrown.

If you register several listeners, the first one starts first and ends last. Calling `AddDiagnosticEventListener<FetchListener>()` twice adds one listener.

Foam does not call a listener for a step that is canceled before it starts.

## Use a listener without a container

In a script or a test, pass the listeners to a `StepRuntime` and the runtime to the executor:

```csharp
var executor = new StepExecutor(
    new StepRuntime(new FetchListener(logger)), services);
```

The second argument is the service provider for the steps. To run something else instead of a step in a test, [replace the step](./testing.md#replace-a-step).

# What observing costs

Observing does not change how Foam runs an operation. The same generated code runs, with the same results, exceptions and stack traces. The cost is the call to your listener, or to the one that `AddInstrumentation()` adds, on every run of a selected step.

Each run of a traced step creates one span, also in loops and in recursion. When nothing collects the spans, Foam creates none, but it still calls the listener.

To limit the cost, select only the steps you want to know more about, using a filter for tracing or `CanHandle` in a listener. Foam asks `CanHandle` about a call when that call first runs and keeps the answer, so a call you do not select costs almost nothing afterward.
