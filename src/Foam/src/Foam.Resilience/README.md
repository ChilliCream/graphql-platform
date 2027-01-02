# Foam.Resilience

Add `Foam.Resilience` when a step needs to retry a temporary failure or request cancellation at a deadline. The package brings in Foam and its compiler support. Use the .NET 11 SDK and a console app targeting `net11.0` with implicit imports enabled.

Replace `Program.cs` with this example. The first call to read the document reports `Busy`. The second succeeds.

```csharp
using Foam;
using Foam.Resilience;
using static Foam.Flow;
using static Foam.Resilience.Schedule;

var reader = new Reader();
var executor = new StepExecutor();
var outcome = await executor.ExecuteAsync(new ReadDocument(reader)) switch
{
    string text => text,
    Busy => "Busy",
    TimedOut => "TimedOut"
};
var calls = reader.Calls == 1 ? "call" : "calls";
Console.WriteLine($"{outcome} ({reader.Calls} {calls})");

internal sealed record Busy;

internal sealed class Reader
{
    public int Calls { get; private set; }

    public void CountCall() => Calls++;
}

internal static partial class Documents
{
    [Step]
    internal readonly partial record struct Fetch(Reader Reader)
    {
        private Result<string> Execute()
        {
            Reader.CountCall();
            return Reader.Calls == 1 ? Error(new Busy()) : Ok("Ready");
        }
    }
}

[Step]
internal sealed partial record ReadDocument(Reader Reader)
{
    private IStep<string> Execute()
        => Documents.Fetch(Reader)
            .Timeout(TimeSpan.FromSeconds(2))
            .Retry(On<Busy>(RetrySchedule()));

    private static Schedule RetrySchedule() => Recurs(2) & Spaced(TimeSpan.FromMilliseconds(10));
}
```

Run `dotnet run` to see `Ready (2 calls)`. The initial call runs immediately. `Recurs(2)` allows up to two more calls, and `Spaced` waits ten milliseconds before each. The `&` operator stops when either schedule ends and uses the longer delay. Each execution starts with a fresh attempt count and time budget.

`Jittered()` shortens each wait at random to between half and all of its length. `UpTo(TimeSpan.FromSeconds(10))` starts no new attempt later than ten seconds after the first one started. It does not cancel a running attempt; `Timeout` does.

`Retry` visits the same supplied step on each attempt. It returns the first success, a failure other than `Busy`, or the final `Busy` after the schedule ends. Exceptions and request cancellation propagate. The filter matches the declared error type. If you change it to `On<InvalidOperationException>(RetrySchedule())`, the first `Busy` reaches the caller and the example prints `Busy (1 call)`. `On` also takes `when` and `delay`, which read the error to reject a retry or to set the wait; see [Let the error decide](https://chillicream.com/docs/foam/errors/retry#let-the-error-decide) (`docs/errors/retry.md` in the `Foam` package).

Each attempt here has its own two-second deadline. `Timeout` requests cancellation and waits for the child to finish. Pass the injected `CancellationToken` to asynchronous work. If the child acknowledges the deadline with that token, the result is `TimedOut`. An operation that ignores cancellation can finish late with its own outcome. Move `Timeout` after `Retry` to share one deadline across all attempts and waits.
