---
title: "Wrapping Steps"
description: "Write a Foam step that runs another step and adds behavior around it, such as counting its calls."
---

A **wrapper** is a step that runs another step and adds behavior around it, such as counting its calls or opening a transaction for it.

You write a wrapper once and add it wherever you need it, without changing the steps you wrap. The example on this page is `CountCalls`, which counts how often a step is called.

For timing, logging or tracing steps, use a [listener](./observing-steps.md) instead, because it observes steps without requiring changes to your operations.

# Write a wrapper

A wrapper takes the step to run as an input, called `Next` in this example.

`Counter` is a service of your application that holds the count. Foam supplies it to the `RecordCall` step, which adds one to the count.

```csharp
[Step]
public readonly partial record struct RecordCall
{
    private void Execute(Counter counter) => counter.RecordCall();
}

[Step]
public readonly partial record struct CountCalls<T>(IStep<T> Next)
{
    private IStep<T> Execute() => RecordCall().Then(Next);
}
```

A call is counted even if `Next` fails, because the count goes up before `Next` runs. `Then` accepts a step directly when that step does not need the value from the previous step.

`T` is the type of the value that `Next` produces, so the same wrapper works for a step that loads a project or one that returns a number.

The build checks that `Next` appears exactly once on each successful path through the steps described by `Execute`.

# Use the wrapper in an operation

Because the first input of `CountCalls` is a step, Foam generates a `CountCalls` method that you can call on any step.

The `OpenProject` operation loads a project by its ID and counts the call:

```csharp
[Step]
public sealed partial record OpenProject(int Id)
{
    private IStep<Project> Execute() => GetProjectById(Id).CountCalls();
}
```

In `OpenProject`, Foam knows that `CountCalls` wraps `GetProjectById`, so the result of the operation includes `ProjectNotFound`:

```csharp
var message = await executor.ExecuteAsync(OpenProject(1), ct) switch
{
    Project project => $"Opened {project.Name}",
    ProjectNotFound missing => $"Cannot find {missing.Id}"
};
```

Do not pass `GetProjectById(1).CountCalls()` directly to `ExecuteAsync`. If the lookup returns an error, the call throws an `InvalidOperationException` instead of returning that error. Run an operation such as `OpenProject` instead.

`CountCalls` is written to work with any step, without knowing which step it will wrap. Its own result therefore does not list the errors of the wrapped step.

# Choose the position next to Retry

The position of `CountCalls` next to [`Retry`](./errors/retry.md) determines whether you count every attempt or count the whole call once.

In this example, `Begin` opens a transaction on the store and returns `StoreBusy` when the store cannot open one at the moment. `Retry` tries `Begin` one more time after this error:

```csharp
// Counts every attempt.
Begin()
    .CountCalls()
    .Retry(On<StoreBusy>(Recurs(1)))

// Counts one call, including all its attempts.
Begin()
    .Retry(On<StoreBusy>(Recurs(1)))
    .CountCalls()
```

The first attempt might return `StoreBusy` and the second might succeed. In this case, placing `CountCalls` before `Retry` gives a count of two because `Retry` repeats both `Begin` and `CountCalls`. With `CountCalls` after `Retry`, the count is one because `Retry` repeats only `Begin`.

# Handle errors outside the wrapper

A wrapper cannot handle the errors of the step it runs. It works with any step, so it does not know which errors `Next` can return.

To handle an error, use [`OrElse`](./errors/handling-errors.md#orelse) in the operation. It lets you run another step after an expected error. Calling `OrElse` on `Next` inside the wrapper fails the build with [FOAM507](./diagnostics/foam507.md).

To count only the lookups that find no project, write a step called `CountMiss` instead of using the `CountCalls` wrapper. The step records the missing project in the counter and returns `ProjectNotFound` again so that the caller still receives the error:

```csharp
[Step]
public readonly partial record struct CountMiss(int Id)
{
    private Result<Project> Execute(Counter counter)
    {
        counter.RecordCall();
        return Error(new ProjectNotFound(Id));
    }
}
```

In the `Execute` method of the operation, use `OrElse` to run `CountMiss` when `GetProjectById` returns `ProjectNotFound`:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
    .OrElse(error => error switch
    {
        ProjectNotFound missing => CountMiss(missing.Id),
        _ => error
    })
select project
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .OrElse(error => error switch
    {
        ProjectNotFound missing => CountMiss(missing.Id),
        _ => error
    })
```

</Fluent>
</SyntaxTabs>

Using `CountCalls` on the same lookup as well would count a missing project twice.
