---
title: "FOAM923"
metaTitle: "FOAM923: Cleanup canceled after success - Foam"
description: "Cleanup canceled after success: what this Foam runtime error means and how to fix it."
---

**Cleanup canceled after success.** This is a runtime error. Foam throws it while your code runs.

# What you saw

```text wrap
[FOAM923] Step 'Foam.DisposeResource<Lease>': Cleanup was canceled after the body succeeded. Cleanup raised 'System.OperationCanceledException'. Correct the release step so that it does not observe a canceled token. Inspect 'InnerException' for the original exception. Do not keep a request or deadline token in a resource that cleanup uses. See https://chillicream.com/docs/foam/diagnostics/foam923 or docs/diagnostics/foam923.md in the Foam package.
```

The message names the release step and its source location when available. Here the step is Foam's implicit disposer for `Lease`.

# Why it fires

After a successful body, automatic disposal or an explicit cleanup step in `Using` or `Finally` threw an `OperationCanceledException`. Foam runs cleanup with `CancellationToken.None`, but cleanup can still observe a token it captured earlier. Foam wraps the original exception in a `CleanupException` so the caller sees a faulted task rather than a canceled task or a `TimedOut` failure. `InnerException` holds the original instance. `BodyException` and `BodyFailure` are both null.

Other thrown exceptions propagate unchanged after a successful body. If the body also failed, [FOAM917](./foam917.md) preserves both faults instead.

# How to fix it

Run each example separately as `Program.cs`. The first example keeps a canceled request token in a lease. The body succeeds, but `Dispose` observes the canceled token and raises FOAM923.

```csharp
using System;
using System.Threading;
using Foam;
using static Foam.Flow;

var lease = new Lease(new CancellationToken(canceled: true));
await new StepExecutor().ExecuteAsync(Using(Ok(lease), _ => Ok(42)));

sealed class Lease(CancellationToken requestToken) : IDisposable
{
    public void Dispose() => requestToken.ThrowIfCancellationRequested();
}
```

Release the lease without consulting the request token. This example prints `Released` and then `42`.

```csharp
using System;
using Foam;
using static Foam.Flow;

var result = await new StepExecutor().ExecuteAsync(Using(Ok(new Lease()), _ => Ok(42)));
Console.WriteLine(result.Value);

sealed class Lease : IDisposable
{
    public void Dispose() => Console.WriteLine("Released");
}
```

If a release step needs a cancellation token parameter, use the token Foam supplies to that step, not one saved by the body. See [resource cleanup](../resources/index.md#finally).

# What not to do

Do not catch `CleanupException` and rethrow its `InnerException` inside `Timeout` or a `Provide` that translates cancellation. If the inner exception carries the canceled scope token and the caller has not canceled, unwrapping makes the cleanup fault look like cancellation of the body. `Timeout` can return `TimedOut`, and a translating `Provide` can return the declared failure from its callback. Let `CleanupException` propagate unchanged and use `InnerException` only to inspect the original fault.

# Related

- [FOAM906: Declared cleanup failure](./foam906.md): cleanup returns a declared failure instead of throwing.
- [FOAM917: Cleanup and body faults](./foam917.md): both the body and cleanup fail.
- [Timeout and cancellation scopes](../errors/timeout.md): when a scope translates cancellation to a declared failure.
