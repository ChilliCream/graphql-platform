---
title: "FOAM917"
metaTitle: "FOAM917: Cleanup and body faults - Foam"
description: "Cleanup and body faults: what this Foam runtime error means and how to fix it."
---

**Cleanup and body faults.** This is a runtime error. Foam throws it while your code runs.

# What you saw

If cleanup throws an exception:

```text wrap
[FOAM917] Step 'Release' at 'Program.cs(10,52)': Cleanup failed after the body failed. Cleanup raised 'System.ObjectDisposedException'. Inspect the cleanup exception and correct the release step. Inspect 'BodyException' or 'BodyFailure' separately. See https://chillicream.com/docs/foam/diagnostics/foam917 or docs/diagnostics/foam917.md in the Foam package.
```

If cleanup returns a declared failure:

```text wrap
[FOAM917] Cleanup failed after the body failed. Cleanup raised 'System.InvalidOperationException'. Inspect the cleanup exception and correct the release step. Inspect 'BodyException' or 'BodyFailure' separately. See https://chillicream.com/docs/foam/diagnostics/foam917 or docs/diagnostics/foam917.md in the Foam package.
```

# Why it fires

When the body of `Finally` or `Using` throws or returns a declared failure, Foam still runs cleanup, including automatic disposal for `Using` after successful acquisition. If cleanup also throws or returns a declared failure, Foam throws a `CleanupException` so neither fault is lost: `InnerException` holds the cleanup exception, and `BodyException` or `BodyFailure` holds the original body fault. If only cleanup faults, Foam reports [FOAM923](./foam923.md) for a thrown cancellation and [FOAM906](./foam906.md) for a declared cleanup failure. Other exceptions propagate unchanged.

# How to fix it

Run each example separately as `Program.cs`. The hand-written steps on this page use an API that is still [planned](../execution-plans.md).

## Cleanup throws after the body faults

`Read` throws a `FormatException`. The `Finally` cleanup then closes the same lease twice, and the second close throws.

```csharp
using System;
using Foam;
using static Foam.Flow;
using static Steps;

await new StepExecutor().ExecuteAsync(ReadWithLease(new Lease()));
[Step]
public sealed partial record ReadWithLease(Lease Lease)
{
    private IStep<int> Execute() => Read().Finally(Release(Lease));
}

[Step]
public sealed partial record Read
{
    private Result<int> Execute() => throw new FormatException();
}

[Step]
public sealed partial record Release(Lease Lease)
{
    private Result<Unit> Execute()
    {
        Lease.Close();
        Lease.Close();
        return Ok();
    }
}

public sealed class Lease
{
    private bool _closed;

    public void Close()
    {
        if (_closed)
        {
            throw new ObjectDisposedException(nameof(Lease));
        }

        _closed = true;
    }
}
```

Close the lease once and return `Ok()`. The body still throws its original `FormatException`; the example catches it and prints `FormatException`. If automatic disposal in `Using` throws, inspect and correct `Dispose` or `DisposeAsync` in the same way.

```csharp
using System;
using Foam;
using static Foam.Flow;
using static Steps;

try
{
    await new StepExecutor().ExecuteAsync(ReadWithLease(new Lease()));
}
catch (FormatException error)
{
    Console.WriteLine(error.GetType().Name);
}

[Step]
public sealed partial record ReadWithLease(Lease Lease)
{
    private IStep<int> Execute() => Read().Finally(Release(Lease));
}

[Step]
public sealed partial record Read
{
    private Result<int> Execute() => throw new FormatException();
}

[Step]
public sealed partial record Release(Lease Lease)
{
    private Result<Unit> Execute()
    {
        Lease.Close();
        return Ok();
    }
}

public sealed class Lease
{
    private bool _closed;

    public void Close()
    {
        if (_closed)
        {
            throw new ObjectDisposedException(nameof(Lease));
        }

        _closed = true;
    }
}
```

## Cleanup returns a declared failure after the body faults

The `Using` body returns a declared failure. The release step checks whether the draft is empty before clearing it and returns another failure. This example uses public fluent `Using` outside a generated `[Step]` composition, where FOAM503 does not check the release contract.

```csharp
using System.Text;
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

var step = Using(
    Ok(new StringBuilder()),
    draft => draft.Length == 0 ? (Result<Unit>)Error(new DraftRejected()) : Ok(),
    draft => new ReleaseDraft(draft));
await new StepExecutor().ExecuteAsync(step);

sealed record DraftRejected;
sealed record EmptyDraft;

sealed record ReleaseDraft(StringBuilder Draft) : IStep<Unit>
{
    private static readonly Plan<ReleaseDraft, Unit> s_plan = new(
        PlanNode.LeafAsync<ReleaseDraft, Unit>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<Unit> IStep<Unit>.Plan => s_plan;

    private ValueTask<Result<Unit>> Execute()
    {
        if (Draft.Length == 0)
        {
            return new(Error(new EmptyDraft()));
        }

        Draft.Clear();
        return new(Ok());
    }
}
```

Keep fallible validation in the body. The release step only clears the draft and returns `Ok()`. The run returns the original declared failure without throwing, and the example prints its type, `DraftRejected`.

```csharp
using System;
using System.Text;
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

var step = Using(
    Ok(new StringBuilder()),
    draft => draft.Length == 0 ? (Result<Unit>)Error(new DraftRejected()) : Ok(),
    draft => new ReleaseDraft(draft));
var result = await new StepExecutor().ExecuteAsync(step);
Console.WriteLine(result.Error.Type.Name);

sealed record DraftRejected;

sealed record ReleaseDraft(StringBuilder Draft) : IStep<Unit>
{
    private static readonly Plan<ReleaseDraft, Unit> s_plan = new(
        PlanNode.LeafAsync<ReleaseDraft, Unit>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<Unit> IStep<Unit>.Plan => s_plan;

    private ValueTask<Result<Unit>> Execute()
    {
        Draft.Clear();
        return new(Ok());
    }
}
```

# Related

- [FOAM906: Declared cleanup failure](./foam906.md): a cleanup step returned a declared failure rather than `Ok()`.
- [FOAM503: Fallible cleanup](./foam503.md): the compile-time release contract for generated compositions.
- [Clean up without acquiring anything](../resources/index.md#finally) and [commit after success and release on exit](../resources/index.md#using): when to use `Finally` or `Using`.
