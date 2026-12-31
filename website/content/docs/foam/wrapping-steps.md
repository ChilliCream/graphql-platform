---
title: "Wrapping Steps"
description: "Write a Foam step that runs another step and adds behavior around it, such as counting its calls."
---

A **wrapper** is a step that runs another step and adds behavior around it, such as counting its calls or opening a transaction for it.

You write a wrapper once and add it wherever you need it, without changing the steps you wrap. The example on this page is `CountCalls`, which counts how often a step is called.

For timing, logging or tracing steps, use a [listener](./observing-steps.md) instead, because it observes steps without requiring changes to your operations.

# Write a wrapper

A wrapper takes the step to run as an input, called `Next` in this example. Group your wrappers in `Operators`. In a project that uses the `ProjectTracker` namespace, add `global using static ProjectTracker.OperatorsExtensions;` once. This lets you write `CountCalls(step)` as well as `step.CountCalls()`.

`Counter` is a service of your application that holds the count. Foam supplies it to the `Calls.Record` step, which adds one to the count.

```csharp
public static partial class Calls
{
    [Step]
    public readonly partial record struct Record
    {
        private void Execute(Counter counter) => counter.RecordCall();
    }
}

public static partial class Operators
{
    [Step]
    public readonly partial record struct CountCalls<T>(IStep<T> Next)
    {
        private IStep<T> Execute() => Calls.Record().Then(Next);
    }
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
    private IStep<Project> Execute() => Projects.GetById(Id).CountCalls();
}
```

In `OpenProject`, Foam knows that `CountCalls` wraps `Projects.GetById`, so the result of the operation includes `ProjectNotFound`:

```csharp
var message = await executor.ExecuteAsync(new OpenProject(1), ct) switch
{
    Project project => $"Opened {project.Name}",
    ProjectNotFound missing => $"Cannot find {missing.Id}"
};
```

`CountCalls` is written to work with any step, without knowing which step it will wrap. Its own result therefore does not list the errors of the wrapped step.

You can still pass `Projects.GetById(1).CountCalls()` directly to `ExecuteAsync`. You then get a plain `Result<Project>`, whose `Error` is a `Failure` with the type and the value of the error. The compiler cannot tell you which errors to handle, so run an operation such as `OpenProject` when you need a case for each of them.

A wrapper that is not generic has a result type of its own. The errors of its child are the case `Failure` in it, unless the wrapper [handles every error](#handle-the-errors-of-the-child).

# Choose the position next to Retry

The position of `CountCalls` next to [`Retry`](./errors/retry.md) determines whether you count every attempt or count the whole call once.

In this example, `Transactions.Begin` opens a transaction on the store and returns `StoreBusy` when the store cannot open one at the moment. `Retry` tries `Transactions.Begin` one more time after this error:

```csharp
// Counts every attempt.
Transactions.Begin()
    .CountCalls()
    .Retry(On<StoreBusy>(Recurs(1)))

// Counts one call, including all its attempts.
Transactions.Begin()
    .Retry(On<StoreBusy>(Recurs(1)))
    .CountCalls()
```

The first attempt might return `StoreBusy` and the second might succeed. In this case, placing `CountCalls` before `Retry` gives a count of two because `Retry` repeats both `Transactions.Begin` and `CountCalls`. With `CountCalls` after `Retry`, the count is one because `Retry` repeats only `Transactions.Begin`.

# Limit calls

A wrapper can limit how many times a request calls a step. In this example, `CallBudget` keeps track of how many calls the request has used, and `LimitCalls` checks the budget before it runs `Next`. Both are part of your application, not Foam.

When the budget runs out, `Calls.Use` returns `CallLimitReached` and `Next` does not run. The caller can handle `CallLimitReached` like any other [expected error](./errors/handling-errors.md).

```csharp
public sealed record CallLimitReached(int Limit);

public sealed class CallBudget(int limit)
{
    private int _used;

    public int Limit => limit;

    public bool TryUse() => Interlocked.Increment(ref _used) <= limit;
}

public static partial class Calls
{
    [Step]
    public readonly partial record struct Use
    {
        private Result<Unit> Execute(CallBudget budget)
            => budget.TryUse()
                ? Ok()
                : Error(new CallLimitReached(budget.Limit));
    }
}

public static partial class Operators
{
    [Step]
    public sealed partial record LimitCalls<T>(IStep<T> Next)
    {
        private IStep<T> Execute() => Calls.Use().Then(Next);
    }
}
```

Register `CallBudget` as a scoped service to give each request its own budget. This registration allows up to 20 calls per request:

```csharp
services.AddScoped(_ => new CallBudget(20));
```

Put `LimitCalls` on the call you want to limit. Both operations below use one call for each project they fetch. `LoadProjects` fetches one project at a time, while `LoadProjectsAtOnce` lets the fetches overlap.

```csharp
[Step]
public sealed partial record LoadProjects(ImmutableArray<int> Ids)
{
    private IStep<ImmutableArray<Project>> Execute()
        => ForEach(Ids, id => Projects.Fetch(id).LimitCalls());
}

[Step]
public sealed partial record LoadProjectsAtOnce(ImmutableArray<int> Ids)
{
    private IStep<ImmutableArray<Project>> Execute()
        => ParallelForEach(Ids, id => Projects.Fetch(id).LimitCalls());
}
```

All calls with `LimitCalls` in the same request scope share the budget, even in loops and nested operations. `Interlocked.Increment` lets overlapping steps update the count safely. Only the calls you wrap count. If a wrapped leaf sends five HTTP requests, it still uses just one call.

As with `CountCalls`, the position of `LimitCalls` next to `Retry` matters. Here `Retry` allows up to four more attempts after the first:

```csharp
// Limits each attempt.
Transactions.Begin()
    .LimitCalls()
    .Retry(On<StoreBusy>(Recurs(4)))

// Limits the whole call, including all its attempts.
Transactions.Begin()
    .Retry(On<StoreBusy>(Recurs(4)))
    .LimitCalls()
```

Suppose the budget has three calls left and `Transactions.Begin` always returns `StoreBusy`. With `LimitCalls` before `Retry`, each attempt uses one call. The fourth attempt stops at `Calls.Use`. `Retry` only retries `StoreBusy`, so it returns `CallLimitReached` to the caller. With `LimitCalls` after `Retry`, all five attempts together use one call and the caller gets `StoreBusy`.

| To                                           | Use                                                                                                                                          |
| -------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------- |
| Count or time a step wherever it runs        | A [listener](./observing-steps.md#write-a-listener) or the [`foam.step.duration` histogram](./observing-steps.md#measure-with-opentelemetry) |
| Count the calls at one place in an operation | A wrapper such as `CountCalls`                                                                                                               |
| Stop after a number of calls                 | A wrapper that returns an error, such as `LimitCalls`                                                                                        |
| Check the number of calls in a test          | [`CallLog`](./testing.md#check-which-steps-ran)                                                                                              |

# Handle the errors of the child

A wrapper can handle the errors of the step it runs. `OrNull` returns `null` when `Next` fails, whatever the error is:

```csharp
public static partial class Operators
{
    [Step]
    public sealed partial record OrNull<T>(IStep<T> Next) where T : class
    {
        private IStep<T?> Execute() => Next.Map(value => (T?)value).OrElse(_ => Ok<T?>(null));
    }
}
```

Put it around everything that decides whether the caller gets the value:

```csharp
[Step]
public sealed partial record OpenForEditing(int Id)
{
    private IStep<Project?> Execute()
        => OrNull(
            from project in Projects.GetById(Id)
            where Projects.CanWrite(project)
            select project);
}
```

The caller gets `null` for a project that does not exist and for one that it may not change. `OpenForEditing` has no errors left, not even `AccessDenied`, which would tell the caller that the project exists.

`OrNull` hides **every** error, also one that you add to a step later, such as a store that is busy. Use it only where the reason must not reach the caller. An exception still passes through. `where T : class` is needed because an unconstrained `T?` cannot be `null` for a value type such as `int`.

To handle only some errors, name their types and pass on the rest. The callers of this wrapper no longer see `StoreBusy`, and still see every other error:

```csharp
public static partial class Operators
{
    [Step]
    public sealed partial record HideBusy<T>(IStep<T> Next, T Fallback)
    {
        private IStep<T> Execute()
            => Next.OrElse(error => error switch
            {
                StoreBusy => Ok(Fallback),
                _ => error
            });
    }
}
```

A wrapper works with any step, so it does not know which errors `Next` can return. Other handlers, such as an arm with a condition, fail the build with [FOAM507](./diagnostics/foam507.md).

## A check inside does not count outside

When a wrapper can succeed although its child failed, Foam forgets everything that the child checked. In this example, `OrDefault` turns a denied check into a success, so `Projects.CanWrite` inside it proves nothing about the project:

```csharp
public static partial class Operators
{
    [Step]
    public sealed partial record OrDefault(IStep<Unit> Next)
    {
        private IStep<Unit> Execute() => Next.OrElse(_ => Ok());
    }
}
```

```csharp
from project in Projects.GetById(Id)
where OrDefault(Projects.CanWrite(project))
from renamed in Projects.Write.Rename(project, Name) // FOAM401
select renamed
```

Put the step that needs the check inside the wrapper too, or leave the check outside it.

Foam trusts the contract of a handwritten wrapper from another assembly: if it hides errors of its child without declaring that, a check inside it still counts.

# Handle errors outside the wrapper

When only one operation needs to handle an error, use [`OrElse`](./errors/handling-errors.md#orelse) in that operation. It lets you run another step after an expected error, and it knows which errors the step before it can return.

To count only the lookups that find no project, write a step called `Projects.CountMiss` instead of using the `CountCalls` wrapper. The step records the missing project in the counter and returns `ProjectNotFound` again so that the caller still receives the error:

```csharp
public static partial class Projects
{
    [Step]
    public readonly partial record struct CountMiss(int Id)
    {
        private Result<Project> Execute(Counter counter)
        {
            counter.RecordCall();
            return Error(new ProjectNotFound(Id));
        }
    }
}
```

In the `Execute` method of the operation, use `OrElse` to run `Projects.CountMiss` when `Projects.GetById` returns `ProjectNotFound`:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
    .OrElse(error => error switch
    {
        ProjectNotFound missing => Projects.CountMiss(missing.Id),
        _ => error
    })
select project
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .OrElse(error => error switch
    {
        ProjectNotFound missing => Projects.CountMiss(missing.Id),
        _ => error
    })
```

</Fluent>
</SyntaxTabs>

Using `CountCalls` on the same lookup as well would count a missing project twice.

# Require a scope

Some steps may only run inside a certain wrapper. `Orders.Write.Save`, for example, should always be part of a transaction. Put `[Requires<TransactionScope>]` on `Orders.Write` so that every step in the group, including one added later, must run inside a [`Provide`](./resources/transactions.md#provide) of a `TransactionScope`.

`TransactionScope` is a class that you write. It only names the scope and holds no data, so one shared instance is enough:

```csharp
using System;
using Foam;
using static Foam.Flow;
using static Shop.OperatorsExtensions;

namespace Shop;

public interface IOrderStore
{
    IDisposable Begin();
    void Commit();
    void Save(int id);
}

public sealed class TransactionScope
{
    private TransactionScope() { }

    public static TransactionScope Instance { get; } = new();
}

public static partial class Transactions
{
    [Step]
    public readonly partial record struct Begin
    {
        private IDisposable Execute(IOrderStore store) => store.Begin();
    }
}

public static partial class Transactions
{
    [Step]
    public readonly partial record struct Commit
    {
        private void Execute(IOrderStore store) => store.Commit();
    }
}

public static partial class Operators
{
    [Step]
    public sealed partial record Transaction<T>(IStep<T> Next)
    {
        private IStep<T> Execute()
            => Using(
                Transactions.Begin(),
                _ => Provide(Next, TransactionScope.Instance)
                    .Do(Transactions.Commit()));
    }
}

public static partial class Orders
{
    [Requires<TransactionScope>]
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Save(int Id)
        {
            private void Execute(IOrderStore store) => store.Save(Id);
        }

        [Step]
        public sealed partial record SaveBoth(int First, int Second)
        {
            private IStep<Unit> Execute()
                => Orders.Write.Save(First).Then(Orders.Write.Save(Second));
        }
    }
}

[Step]
public sealed partial record PlaceOrders(int First, int Second)
{
    private IStep<Unit> Execute() => Transaction(Orders.Write.SaveBoth(First, Second));
}
```

Without `Transaction(...)` in `PlaceOrders`, the build fails with [FOAM501](./diagnostics/foam501.md). The wrapper can also open the scope through another wrapper.

The build checks that a `Provide` surrounds the call, not that a transaction is open. `Transaction` has to begin and commit it, so provide `TransactionScope.Instance` only there.

Only the build makes this check. An executor that runs `Orders.Write.Save` directly runs it without a transaction. If the step must also fail at run time, add the parameter `[Scoped] TransactionScope scope` to its `Execute` method. Without the scope, the step then throws an exception ([FOAM905](./diagnostics/foam905.md)).

If steps in other projects require the scope, `TransactionScope` must be public. Its `Instance` can stay internal, and then only wrappers in its own project can provide it.

When a wrapper is not generic, a step can also name the wrapper itself, as in `[Requires<Audit>]` for a wrapper called `Audit`.
