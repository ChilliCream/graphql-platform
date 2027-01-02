# Trace, measure and log steps

Read [SKILL.md](SKILL.md) first. This page adds files to its `ProjectTracker` project. For depth, see the guide on [observing steps](../observing-steps.md).

| To                                                      | Use                                                                                                 |
| ------------------------------------------------------- | --------------------------------------------------------------------------------------------------- |
| Get OpenTelemetry spans for steps                       | `services.AddFoam().AddInstrumentation()`                                                           |
| Measure durations, run counts and error rates           | `AddInstrumentation()` and the `ChilliCream.Foam` meter, see [metrics](#measure-with-opentelemetry) |
| Time, count or log selected steps with code of your own | A class derived from `StepListener`, registered once                                                |
| Change what a step does in a test                       | Not a listener: `Replace`, see [testing](testing.md)                                                |
| Add behaviour that a reader should see at the call      | Not a listener: a wrapper, see [wrappers](wrappers.md)                                              |

Tracing, metrics and listeners require no changes to steps or calls. Do not add timing or logging code to a leaf, and do not write a wrapper for it.

## Write a listener

`WriteListener` times every `Projects.Write.Rename` and reports every failed `Projects.CanWrite`.

```csharp
// WriteListener.cs
using System.Collections.Concurrent;
using System.Diagnostics;

namespace ProjectTracker;

public sealed class WriteTimings
{
    private readonly ConcurrentQueue<TimeSpan> _durations = new();

    public int Count => _durations.Count;

    public void Add(TimeSpan duration) => _durations.Enqueue(duration);
}

public sealed class WriteListener(WriteTimings timings) : StepListener
{
    public override bool CanHandle(StepInfo step) => step.Type == typeof(Projects.Write.Rename) || step.Type == typeof(Projects.CanWrite);

    public override IDisposable Execute(StepInfo step) => step.Type == typeof(Projects.Write.Rename) ? new Measurement(timings) : EmptyScope;

    public override void StepError(StepInfo step, Failure failure) => Console.WriteLine($"{step.Name} failed: {failure.Type.Name}");

    private sealed class Measurement(WriteTimings timings) : IDisposable
    {
        private readonly long _startedAt = Stopwatch.GetTimestamp();

        public void Dispose() => timings.Add(Stopwatch.GetElapsedTime(_startedAt));
    }
}
```

| Member to override                              | Called                                                                                                                                                                                                                                                                                                                                           |
| ----------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `CanHandle(StepInfo step)`                      | When a call first runs, not on every run. Foam keeps the answer, and `true` selects the call. A branch that has not run yet is not asked about. Calls of one step type that a composition builds with `new` are asked about together. Decide from `step.Type`, `step.Name`, `step.Location`, which can be `null`, and `step.IsSynchronous` only. |
| `Execute(StepInfo step)`                        | Before a selected step starts. Return the scope of this one run, or `EmptyScope`. Foam disposes it when the step has ended.                                                                                                                                                                                                                      |
| `StepError(StepInfo step, Failure failure)`     | The step returned an error. `failure.Value` is the error, and `failure.Type` its type.                                                                                                                                                                                                                                                           |
| `StepError(StepInfo step, Exception exception)` | The step threw                                                                                                                                                                                                                                                                                                                                   |
| `StepCanceled(StepInfo step)`                   | The step was canceled, also by a `Timeout`                                                                                                                                                                                                                                                                                                       |

A success calls no outcome method: it is a disposed scope without a call before it.

- **A listener is a singleton and is called concurrently.** Its constructor takes singleton services only. Keep the state of one run in the scope that `Execute` returns.
- **A listener must not throw.** Its exception ends the step like an exception of the step.
- **Select only the calls you need**, because the listener is called on every run of a selected step. An observed composition runs its generated method as always and keeps its frame in stack traces.
- **`CanHandle` sees your steps and `Retry` and `Timeout`.** It is not asked about what Foam builds itself to run steps, such as `Then`, `Map` and `WhenAll`.
- **Under `Retry`, a selected step is observed once for each attempt.**
- **`AddDiagnosticEventListener<T>()` adds a type once**, however often it is called, and the container creates the listener. Several listeners nest in the order of registration: the first starts first and ends last.
- **A runtime takes listeners and [replacements](testing.md) together**: `new StepRuntime(listeners, replacements)`. The listener of a replaced call gets the step that the composition calls and the outcome of the function.

## Trace with OpenTelemetry

`AddInstrumentation()` adds a listener that Foam ships. Each run of a selected step gets one activity on the `ActivitySource` named `ChilliCream.Foam`, inside the activity that is current when the step starts. Foam references no OpenTelemetry package, so name the source in the tracer provider of the application: `services.AddOpenTelemetry().WithTracing(tracing => tracing.AddSource("ChilliCream.Foam"));`

| Step                                                           | Traced by default                                                                              |
| -------------------------------------------------------------- | ---------------------------------------------------------------------------------------------- |
| A leaf whose `Execute` returns a `Task` or `ValueTask`         | Yes                                                                                            |
| A composition that calls such a step, directly or further down | Yes                                                                                            |
| A leaf or composition in which nothing waits                   | No. A span around a short calculation costs more than the calculation.                         |
| `Retry` or `Timeout` around such a step                        | Yes: one span of the `Retry` or `Timeout`, and inside it one span of the step for each attempt |

To choose yourself, pass a selection: `AddInstrumentation(step => step.Type == typeof(Projects.Write.Rename))`. It replaces the default. A second `AddInstrumentation` call adds nothing, so the selection of the first call stays.

A span has the name of the step, the tag `foam.step.type` with the full type name and, when a composition writes the call, `code.file.path` and `code.line.number`. It never holds the inputs or the value of a step.

| Outcome of the step      | Span                                                                                                                 |
| ------------------------ | -------------------------------------------------------------------------------------------------------------------- |
| Success, or cancellation | Status unset                                                                                                         |
| Error                    | The tag `error.type` holds the full name of the error type. Status unset.                                            |
| Exception                | An `exception` event with message and stack trace, and status `Error`. Keep personal data out of exception messages. |

The program registers both listeners and prints each span when it ends, where an application would export it.

```csharp
// Program.cs
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using ProjectTracker;

using var spans = new ActivityListener
{
    ShouldListenTo = source => source.Name == "ChilliCream.Foam",
    Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
    ActivityStopped = span => Console.WriteLine(
        $"Span {span.DisplayName} in {span.Parent?.DisplayName ?? "no span"}: {span.GetTagItem("error.type") ?? "ok"}")
};
ActivitySource.AddActivityListener(spans);

var services = new ServiceCollection();
services.AddSingleton<ProjectStore>().AddSingleton<WriteTimings>();
services.AddFoam().AddDiagnosticEventListener<WriteListener>().AddInstrumentation();
await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var executor = scope.ServiceProvider.GetRequiredService<IStepExecutor>();

await executor.ExecuteAsync(new RenameProject(1, "Launch"));
await executor.ExecuteAsync(new RenameProject(2, "Launch"));
Console.WriteLine($"Timed writes: {provider.GetRequiredService<WriteTimings>().Count}");

// Without a container, pass the listeners to the runtime and the runtime to the executor.
var timings = new WriteTimings();
var plain = new StepExecutor(new StepRuntime(new WriteListener(timings)), provider);
await plain.ExecuteAsync(new RenameProject(2, "Launch"));
```

```text
Span Projects.Write.Rename in RenameProject: ok
Span RenameProject in no span: ok
Projects.CanWrite failed: AccessDenied
Span RenameProject in no span: ProjectTracker.AccessDenied
Timed writes: 1
Projects.CanWrite failed: AccessDenied
```

`Projects.GetById` and `Projects.CanWrite` have no span, because nothing waits in them. `Projects.Write.Rename` returns a `Task`, so it has one, and so has `RenameProject`, which calls it.

## Measure with OpenTelemetry

Use the same `AddInstrumentation()` call and filter for spans and metrics. Subscribe to either or both. For metrics, use `services.AddOpenTelemetry().WithMetrics(metrics => metrics.AddMeter("ChilliCream.Foam"));`. Each run of a selected step adds its duration in seconds to `foam.step.duration`, a histogram that counts runs by duration range. It includes runs whose traces are not sampled.

| To find          | Use                                                                                                                                             |
| ---------------- | ----------------------------------------------------------------------------------------------------------------------------------------------- |
| Runs of one step | Select its full type name in `foam.step.type` and read the histogram count. There is no separate counter. Each `Retry` attempt counts as a run. |
| Errors           | Count values with `error.type`, the type of the expected error or exception. Success and cancellation have no `error.type`.                     |
| Error rate       | Divide the error count by the run count for the same step type and time period.                                                                 |

Do not add up different step types. An operation includes the time of its steps, and an unhandled error counts for the step and each operation it passes through.

## Plan for the cost

- **The runtime calls the instrumentation listener on every run of a selected step**, even when nothing collects spans or metrics. With the default selection, that is every asynchronous step and every composition that calls one.
- **A loop creates one span for each run.** `ForEach` over 1,000 items with an asynchronous step creates 1,000 spans of that step. Select fewer calls, or trace the composition and not the item step.
- **Observing changes no result, no exception and no `AsyncLocal<T>` value** that your `[Step]` records return, throw or read. Only a step written by hand, without `[Step]`, can [behave differently](../runtime-plans.md#observe-steps-with-listeners).
