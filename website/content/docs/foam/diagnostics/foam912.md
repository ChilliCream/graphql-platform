---
title: "FOAM912"
metaTitle: "FOAM912: Non-disposable resource - Foam"
description: "Non-disposable resource: what this Foam runtime error means and how to fix it."
---

**Non-disposable resource.** This is a runtime error. Foam throws it while your code runs.

# What you saw

Calling the two-argument `Using` throws an `ArgumentException` with this message:

```text wrap
[FOAM912] Cannot release the resource automatically. The resource from 'acquire' implements neither 'IDisposable' nor 'IAsyncDisposable'. Supply an explicit release step to 'Using'. See https://chillicream.com/docs/foam/diagnostics/foam912 or docs/diagnostics/foam912.md in the Foam package.
```

# Why it fires

The two-argument `Flow.Using` overload checks the acquire step's declared result type when building the plan, before acquisition or body execution. If that type (or its underlying type for a nullable value type) implements neither `IDisposable` nor `IAsyncDisposable`, Foam cannot release the resource automatically. Even a disposable instance fails this check if the acquire step returns it as `object`.

This example calls the public fluent API outside a declared composition. In a declared composition, Foam reports [FOAM504](./foam504.md) at build time instead.

# How to fix it

The hand-written steps on this page use an API that is still [planned](../execution-plans.md).

## The acquired type has no disposal interface

`StringBuilder` implements neither disposal interface, so `Using` rejects the acquire step before anything runs.

```csharp
using System.Text;
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

var draft = new StringBuilder("Draft");
var read = Using(Ok(draft), buffer => new ReadDraft(buffer));
await new StepExecutor().ExecuteAsync(read);

sealed record ReadDraft(StringBuilder Buffer) : IStep<int>
{
    private static readonly Plan<ReadDraft, int> s_plan = new(
        PlanNode.LeafAsync<ReadDraft, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute()
        => new(Ok(Buffer.Length));
}
```

Pass an explicit release step as the third argument to `Using`. The release step owns cleanup. Here it clears the acquired buffer and returns `Ok()`.

```csharp
using System;
using System.Text;
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

var draft = new StringBuilder("Draft");
var read = Using(Ok(draft), buffer => new ReadDraft(buffer), buffer => new ClearDraft(buffer));
var result = await new StepExecutor().ExecuteAsync(read);
Console.WriteLine($"Read succeeded: {result.IsOk}");
Console.WriteLine($"Draft cleared: {draft.Length == 0}");

sealed record ReadDraft(StringBuilder Buffer) : IStep<int>
{
    private static readonly Plan<ReadDraft, int> s_plan = new(
        PlanNode.LeafAsync<ReadDraft, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute()
        => new(Ok(Buffer.Length));
}

sealed record ClearDraft(StringBuilder Buffer) : IStep<Unit>
{
    private static readonly Plan<ClearDraft, Unit> s_plan = new(
        PlanNode.LeafAsync<ClearDraft, Unit>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<Unit> IStep<Unit>.Plan => s_plan;

    private ValueTask<Result<Unit>> Execute()
    {
        Buffer.Clear();
        return new(Ok());
    }
}
```

The corrected example completes without `FOAM912`. The read succeeds and the buffer is cleared.

# Related

- [FOAM504: Missing resource release](./foam504.md): the build-time diagnostic for a missing release in a declared composition.
- [FOAM906: Declared cleanup failure](./foam906.md): an explicit release step must return success.
- [Resources and cleanup](../resources/index.md): use `Using` to own resource lifetime and supply explicit cleanup.
