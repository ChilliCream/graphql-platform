---
title: "Retry"
description: "Run a Foam step again after an expected error you choose, and set how often to try and how long to wait."
---

`Retry` runs a step again after an expected error you choose. It comes from `Foam.Resilience`, a separate package from `Foam`. The examples on this page need these two imports:

```csharp
using Foam.Resilience;
using static Foam.Resilience.Schedule;
```

Some errors go away if you wait a moment. In this example, the `Transactions.Begin` step opens a lease, which is a handle for working with a store. When no lease is free, it returns the [expected error](./index.md#expected-errors-and-exceptions) `StoreBusy`. `On<StoreBusy>(...)` tells Foam to retry after this error, with a first wait of 100 milliseconds:

<SyntaxTabs>
<Linq>

```csharp
from lease in Transactions.Begin()
    .Retry(On<StoreBusy>(
        Recurs(3) & Exponential(TimeSpan.FromMilliseconds(100))))
select lease
```

</Linq>
<Fluent>

```csharp
Transactions.Begin()
    .Retry(On<StoreBusy>(
        Recurs(3) & Exponential(TimeSpan.FromMilliseconds(100))))
```

</Fluent>
</SyntaxTabs>

<FoamVisual name="retry" caption="The wait doubles after each failed try." />

`Recurs(3)` allows three retries after the first attempt, so `Transactions.Begin` can run at most four times. If the last attempt also returns `StoreBusy`, the caller receives the error from that attempt.

Any other expected error or any exception reaches the caller immediately, without another attempt.

The type you name in `On<...>` must be exactly the type that the step passes to `Error(...)`. When Foam knows every error that the step can return, naming an error type that the step cannot return produces a build warning with [FOAM313](../diagnostics/foam313.md).

`Recurs(3) & Exponential(...)` is a schedule. [Schedules](#schedules) lists the other ways to set the number of attempts and the waits.

# Retry only work that is safe to repeat

Put `Retry` on the individual step that can fail temporarily, because it repeats everything it is called on, including steps that have already succeeded.

In this example, `Projects.Write.Add` saves a new project and `Projects.NotifyOwner` then sends an email to the project owner. `Projects.NotifyOwner` returns a `MailServerBusy` error when the mail server refuses to accept the email.

<DoDont>
<Dont title="Repeats the save when only the email failed">

<SyntaxTabs>
<Linq>

```csharp
(from project in Projects.Write.Add(Name, Owner)
 from _ in Projects.NotifyOwner(project)
 select project)
    .Retry(On<MailServerBusy>(Recurs(3)))
```

</Linq>
<Fluent>

```csharp
Projects.Write.Add(Name, Owner)
    .Do(project => Projects.NotifyOwner(project))
    .Retry(On<MailServerBusy>(Recurs(3)))
```

</Fluent>
</SyntaxTabs>

</Dont>
<Do title="Repeats only the email">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.Write.Add(Name, Owner)
from _ in Projects.NotifyOwner(project)
    .Retry(On<MailServerBusy>(Recurs(3)))
select project
```

</Linq>
<Fluent>

```csharp
Projects.Write.Add(Name, Owner)
    .Do(project => Projects.NotifyOwner(project)
        .Retry(On<MailServerBusy>(Recurs(3))))
```

</Fluent>
</SyntaxTabs>

</Do>
</DoDont>

The first version can create a duplicate project, because `Projects.Write.Add` runs again.

An email that the server refused can be sent again safely, but retrying after the server may already have accepted it could send the same email twice.

To retry a whole transaction, see [Transactions](../resources/transactions.md).

# Let the error decide

`Retry` can read the error to decide whether another attempt makes sense and how long to wait.

In this example, `Projects.Write.Import` loads a project from another service. When the service refuses a request because it has received too many, the step returns a `RateLimited` error:

```csharp
public sealed record RateLimited(
    bool IsTransient, TimeSpan? RetryAfter);
```

`IsTransient` tells you whether the problem can go away, and `RetryAfter` contains the wait requested by the service, or `null` if it did not give one.

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.Write.Import(Id)
    .Retry(On<RateLimited>(
        Recurs(3) & Exponential(TimeSpan.FromSeconds(1)),
        when: error => error.IsTransient,
        delay: error => error.RetryAfter))
select project
```

</Linq>
<Fluent>

```csharp
Projects.Write.Import(Id)
    .Retry(On<RateLimited>(
        Recurs(3) & Exponential(TimeSpan.FromSeconds(1)),
        when: error => error.IsTransient,
        delay: error => error.RetryAfter))
```

</Fluent>
</SyntaxTabs>

- If `when` returns `false`, Foam stops retrying and returns the error to the caller immediately.
- If `delay` returns `null`, Foam uses the wait from the schedule.
- If `delay` returns a wait, Foam uses it as it is. `MaxDelay` and `Jittered` do not change it. After a zero or negative wait, Foam retries at once.
- If `when` or `delay` throws an exception, the caller receives it.

The limits set by `Recurs` and `UpTo` still apply when the wait comes from the error.

# Retry after two different errors

`On<...>` names one error. To react to a second one, chain another `Retry`:

```csharp
Projects.Write.Import(Id)
    .Retry(On<RateLimited>(Recurs(2)))
    .Retry(On<StoreBusy>(Recurs(1)))
```

The outer `Retry` runs the inner one again from the start, so the numbers multiply. This example can call `Projects.Write.Import` up to six times.

# Schedules

A schedule decides how many attempts a step gets and how long Foam waits before each retry. You pass it to `Retry` inside `On<...>`.

In the table, `second` stands for `TimeSpan.FromSeconds(1)` and `tenth` stands for `TimeSpan.FromMilliseconds(100)`.

| Schedule                      | Tries in total | Wait before each retry            |
| ----------------------------- | -------------- | --------------------------------- |
| `Recurs(3)`                   | 4              | None                              |
| `Spaced(second)`              | No limit       | 1 s                               |
| `Exponential(tenth)`          | No limit       | 100 ms, 200 ms, 400 ms, and so on |
| `Recurs(3) & Spaced(second)`  | 4              | 1 s                               |
| `Recurs(3) \| Spaced(second)` | No limit       | No wait three times, then 1 s     |

`Spaced` and `Exponential` never stop on their own. To limit the number of attempts, combine them with `Recurs` using `&` rather than `|`.

## Combine two schedules

`a & b` stops retrying as soon as either schedule ends and uses the longer of the two waits. `a | b` continues retrying as long as either schedule allows it and uses the shorter of the two waits.

## Limit each wait

`MaxDelay` caps each wait without changing the number of attempts:

```csharp
// At most 6 tries. Waits: 100, 200, 400, 800, 1000 ms.
Recurs(5) & Exponential(TimeSpan.FromMilliseconds(100))
    .MaxDelay(TimeSpan.FromSeconds(1))
```

## Stop retrying after a set time

`UpTo` sets the time limit after which no new attempt starts. An attempt that started before the limit can keep running and finish after it.

The following schedule also uses `Jittered`, which shortens each wait by a random amount of up to half. This spreads out the retries, making it less likely that callers that failed at the same time will all try again at the same moment.

```csharp
Exponential(TimeSpan.FromMilliseconds(100))
    .MaxDelay(TimeSpan.FromSeconds(1))
    .Jittered()
    .UpTo(TimeSpan.FromSeconds(10))
```

The ten seconds start with the first attempt. If the next wait would take the schedule past that limit, Foam skips the wait and returns the last error to the caller immediately.

To request cancellation of an attempt that is already running, use [`Timeout`](./timeout.md).
