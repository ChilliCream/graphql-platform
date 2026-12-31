---
title: "Timeout"
description: "Set a time limit for a Foam step, make the step react to cancellation, and combine the limit with Retry."
---

`Timeout` sets a time limit for a step and requests cancellation when that time is up. It comes from `Foam.Resilience`, a separate package from `Foam`, so you need `using Foam.Resilience;`. The examples with `Retry` also need `using static Foam.Resilience.Schedule;`.

In this example, `Projects.Fetch` loads a project over HTTP and has two seconds to do so:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.Fetch(Id)
    .Timeout(TimeSpan.FromSeconds(2))
select project
```

</Linq>
<Fluent>

```csharp
Projects.Fetch(Id)
    .Timeout(TimeSpan.FromSeconds(2))
```

</Fluent>
</SyntaxTabs>

<FoamVisual name="timeout" caption="The line shows how much time is left." />

When the step stops because of the request, the caller gets the expected error `TimedOut`. `Timeout` waits for the step to end rather than abandoning it, so the step has to react.

# Make the step react to cancellation

Foam passes a cancellation token to `Execute`. Pass it on to every call that accepts one. Here, `Projects.Fetch` hands it to `ProjectApi`, a class of your own that wraps `HttpClient`:

```csharp
public static partial class Projects
{
    [Step]
    public readonly partial record struct Fetch(int Id)
    {
        private async ValueTask<Result<Project>> Execute(
            ProjectApi api, CancellationToken cancellationToken)
            => await api.FindAsync(Id, cancellationToken) is { } project
                ? Ok(project)
                : Error(new ProjectNotFound(Id));
    }
}
```

The caller gets `TimedOut` when the time is up and the step throws an `OperationCanceledException` that carries the same cancellation token that Foam passed to `Execute`.

When the time is up but the step ends in any other way, the caller gets something else:

- If the step ignores the token, it runs to its end, and the caller gets its late result.
- If the exception carries a different token, such as a linked token you created yourself, or is of a different type, the caller gets that exception.
- If the caller cancels the run, that takes precedence over the timeout. The caller gets an `OperationCanceledException`, even when the time is also up.

# Handle TimedOut

The caller handles `TimedOut` in the same `switch` expression as any other expected error.

`FindProject` is your own operation that runs `Projects.Fetch` with a timeout of two seconds, using the call shown at the top of this page.

```csharp
var message = await executor.ExecuteAsync(new FindProject(id), ct) switch
{
    Project project => $"Found {project.Name}",
    ProjectNotFound missing => $"Cannot find {missing.Id}",
    TimedOut late => $"No answer in {late.Timeout.TotalSeconds} s"
};
```

The `Timeout` property of `TimedOut` contains the time limit you set, not the amount of time that has actually passed.

# Retry and timeout together

The order of `Retry` and `Timeout` decides what the time limit covers. Each method applies to everything it is called on, so the one that comes last also covers the other.

<SyntaxTabs>
<Linq>

```csharp
// One limit for all tries and all waits.
from lease in Transactions.Begin()
    .Retry(On<StoreBusy>(
        Recurs(3) & Spaced(TimeSpan.FromSeconds(1))))
    .Timeout(TimeSpan.FromSeconds(5))
select lease

// A new limit for each try. At most 3 tries.
from project in Projects.Fetch(Id)
    .Timeout(TimeSpan.FromSeconds(2))
    .Retry(On<TimedOut>(Recurs(2)))
select project
```

</Linq>
<Fluent>

```csharp
// One limit for all tries and all waits.
Transactions.Begin()
    .Retry(On<StoreBusy>(
        Recurs(3) & Spaced(TimeSpan.FromSeconds(1))))
    .Timeout(TimeSpan.FromSeconds(5))

// A new limit for each try. At most 3 tries.
Projects.Fetch(Id)
    .Timeout(TimeSpan.FromSeconds(2))
    .Retry(On<TimedOut>(Recurs(2)))
```

</Fluent>
</SyntaxTabs>

In the first form, if the time limit expires during a wait, the wait ends without starting another attempt. The caller gets `TimedOut`. If the limit expires while an attempt is running, that attempt has to react to cancellation, as with any other timeout.

In the second form, `Retry` must name `TimedOut`, or an attempt that times out is not retried.
