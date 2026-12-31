# Errors, recovery, retry and deadlines

Read [SKILL.md](SKILL.md) first. This page adds steps to its `ProjectTracker` project. For depth, see the guides on [handling errors](../errors/handling-errors.md), [Retry](../errors/retry.md) and [Timeout](../errors/timeout.md).

`OrElse`, `MapError` and `Retry` act on the errors a step returns. Exceptions and cancellation by the caller pass through them.

## Declare an error where it happens

Return `Error(new ProjectNotFound(Id))` directly from the leaf's `Execute`. Foam reads the `return` paths to learn which errors the leaf has, and a composition gets the errors of the steps it calls.

When other code reports a failure in its own form, translate each case in the leaf:

```csharp
// FetchProject.cs
namespace ProjectTracker;
public sealed record CatalogBusy;
public enum CatalogStatus { Found, Missing, Busy }
public sealed class RemoteCatalog(int busyReplies)
{
    public int Calls { get; private set; }

    public Task<CatalogStatus> FindAsync(int id, CancellationToken cancellationToken)
        => Task.FromResult(++Calls <= busyReplies ? CatalogStatus.Busy : id < 10 ? CatalogStatus.Found : CatalogStatus.Missing);
}
public static partial class Projects
{
    [Step]
    public readonly partial record struct Fetch(int Id)
    {
        private async Task<Result<Project>> Execute(RemoteCatalog catalog, CancellationToken cancellationToken)
            => await catalog.FindAsync(Id, cancellationToken) switch
            {
                CatalogStatus.Found => Ok(new Project(Id, $"Remote {Id}", false)),
                CatalogStatus.Missing => Error(new ProjectNotFound(Id)),
                CatalogStatus.Busy => Error(new CatalogBusy()),
                var status => throw new InvalidOperationException($"Unexpected status {status}.")
            };
    }
}
```

## Recover or translate

| Operator   | An arm returns                                                           | Use it to                                      |
| ---------- | ------------------------------------------------------------------------ | ---------------------------------------------- |
| `OrElse`   | A step or `Ok(value)` of the source's type, `Error(new X())`, or `error` | Continue with other work or a default value    |
| `MapError` | The new error itself, or `error`                                         | Replace an error with one that fits the caller |

Name the errors you handle and end the switch with `_ => error`, which passes every other error on unchanged. Handle an error in the use case that knows what to do about it. To test a handler, replace the step before it with a function that returns the error, see [testing](testing.md).

```csharp
// FindProject.cs
namespace ProjectTracker;
public sealed record CatalogUnavailable;
[Step]
public sealed partial record FindProject(int Id)
{
    private IStep<Project> Execute()
        => Projects.GetById(Id)
            .OrElse(error => error switch { ProjectNotFound missing => Projects.Fetch(missing.Id), _ => error })
            .MapError(error => error switch { CatalogBusy => new CatalogUnavailable(), _ => error });
}
```

`MapError` is last here, so it also sees the errors of `Projects.Fetch`. An operator handles the errors of everything before it in the chain. `FindProject` can fail with `ProjectNotFound`, from the fetch, and with `CatalogUnavailable`.

The build rejects or warns about these handlers:

```csharp
// Wrong.cs
namespace ProjectTracker;
// Wrong: FOAM304. A bare fallback hides every error, also those added later. Use a switch.
[Step]
public sealed partial record FetchOrLocal(int Id)
{
    private IStep<Project> Execute() => Projects.Fetch(Id).OrElse(Projects.GetById(Id));
}
// Wrong: FOAM310 and CS8509. No arm handles CatalogBusy. End the switch with `_ => error`.
[Step]
public sealed partial record FetchOrPreview(int Id)
{
    private IStep<Project> Execute()
        => Projects.Fetch(Id).OrElse(error => error switch { ProjectNotFound => Ok(new Project(0, "Preview", false)) });
}
// Wrong: FOAM308. An OrElse arm needs a step or `Error(new CatalogUnavailable())`.
[Step]
public sealed partial record FetchTranslated(int Id)
{
    private IStep<Project> Execute()
        => Projects.Fetch(Id).OrElse(error => error switch { CatalogBusy => new CatalogUnavailable(), _ => error });
}
public static partial class Operators
{
    // Wrong: FOAM507. A wrapper (see wrappers.md) names error types without a condition and ends with `_ => error`, or handles all.
    [Step]
    public sealed partial record Guarded(IStep<Project> Next)
    {
        private IStep<Project> Execute()
            => Next.MapError(error => error switch { ProjectNotFound { Id: 1 } => new CatalogUnavailable(), _ => error });
    }
}
```

## Retry and set a deadline

Add the `Foam.Resilience` package. `Retry` runs the step before it again when it fails with the one error named in `On<...>`. `Timeout` cancels the step's `CancellationToken` at the deadline and reports the error `TimedOut`.

```csharp
// ImportProject.cs
using Foam.Resilience;
using static Foam.Resilience.Schedule;
namespace ProjectTracker;
[Step]
public sealed partial record ImportProject(int Id)
{
    private IStep<Project> Execute()
        => Projects.Fetch(Id)
            .Retry(On<CatalogBusy>(Recurs(2) & Spaced(TimeSpan.FromMilliseconds(10))))
            .Timeout(TimeSpan.FromSeconds(5));
}
```

```csharp
// Program.cs
using Foam.Resilience;
using Microsoft.Extensions.DependencyInjection;
using ProjectTracker;

foreach (var busyReplies in new[] { 2, 3 })
{
    var catalog = new RemoteCatalog(busyReplies);
    await using var services = new ServiceCollection().AddSingleton(catalog).BuildServiceProvider();
    var text = await new StepExecutor(services).ExecuteAsync(new ImportProject(7)) switch
    {
        Project project => project.Name,
        ProjectNotFound => "missing",
        CatalogBusy => "busy",
        TimedOut => "too slow"
    };
    Console.WriteLine($"{text} after {catalog.Calls} calls");
}
```

```text
Remote 7 after 3 calls
busy after 3 calls
```

- **Bound every retry.** `Recurs(2)` allows two more attempts. `Spaced` and `Exponential` set the wait, and have no limit of their own. `a & b` stops when either ends and uses the longer wait.
- **Retry the smallest step that is safe to repeat**, such as a read or the opening of a connection. A retry around a commit can write twice.
- **The order decides what is covered.** `.Retry(...).Timeout(...)` sets one deadline for all attempts. `.Timeout(...).Retry(...)` gives each attempt its own deadline.
- **Pass the leaf's `CancellationToken` to its asynchronous calls.** A leaf that ignores the token runs past the deadline.
- **`Retry` runs the same step again.** Keep state out of the step, and let the leaf read what it needs on each run.

### Let the error decide

```csharp
// PayOrder.cs
using Foam.Resilience;
using static Foam.Resilience.Schedule;
namespace ProjectTracker;
public sealed record Card(string Number);
public sealed record RateLimited(bool IsTransient, TimeSpan? RetryAfter);
public interface IPayments { Task<RateLimited?> ChargeAsync(Card card, CancellationToken cancellationToken); }
public static partial class Cards
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Charge(Card Card)
        {
            private async Task<Result<Unit>> Execute(IPayments payments, CancellationToken cancellationToken)
                => await payments.ChargeAsync(Card, cancellationToken) is { } limited ? Error(limited) : Ok();
        }
    }
}
[Step]
public sealed partial record PayOrder(Card Card)
{
    private IStep<Unit> Execute()
        => Cards.Write.Charge(Card).Retry(On<RateLimited>(
            Recurs(5) & Exponential(TimeSpan.FromMilliseconds(100)).MaxDelay(TimeSpan.FromSeconds(5)).Jittered(),
            when: error => error.IsTransient,
            delay: error => error.RetryAfter));
}
```

- The schedule is a backoff: at most five more attempts, a wait that starts at 100 ms and doubles, `MaxDelay` caps each wait at five seconds, and `Jittered` then shortens it at random to between half and all of it.
- `when` decides which failures are retried. A rejected failure goes to the caller unchanged.
- The error's wait replaces the schedule's wait, so `Exponential`, `MaxDelay` and `Jittered` do not change it. To cap it, do so in the lambda. The schedule still limits the attempts.
- A null wait uses the schedule's wait. A zero or negative wait retries at once.
- `schedule.UpTo(budget)` starts no attempt later than the budget after the first one started, and does not wait past it.
- An exception from either lambda reaches the caller.
- `On` names one error type. For two, chain two retries; the outer one runs the inner one again, so the attempts multiply.
