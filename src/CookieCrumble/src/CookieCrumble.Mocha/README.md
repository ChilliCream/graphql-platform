# CookieCrumble.Mocha

Add `CookieCrumble.Mocha` alongside the CookieCrumble adapter for your test framework.
CookieCrumble's source generator discovers `CookieCrumbleMocha`. For manual initialization,
register the test framework and call `new CookieCrumbleMocha().Initialize()` once.

```csharp
using CookieCrumble;
using CookieCrumble.Mocha;

session.Snapshot().MatchMarkdownSnapshot();
Snapshot.Create()
    .AddSagaHistory(saga.History, "Checkout")
    .AddTimeline(session.Snapshot(), "Observed events")
    .MatchMarkdown();
```

A tracking result groups completed dispatches, consumptions and failures. Snapshot its
`Timeline` for chronological order, including retries and worker decisions. Concurrent
handlers may finish in any order. Message IDs are replaced with local numbers and
durations, payloads, headers and exception messages are omitted. Use typed assertions
to check business values and request metadata.
