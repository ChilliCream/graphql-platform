---
title: "FOAM906"
metaTitle: "FOAM906: Declared cleanup failure - Foam"
description: "Declared cleanup failure: what this Foam runtime error means and how to fix it."
---

**Declared cleanup failure.** This is a runtime error. Foam throws it while your code runs.

# What you saw

Either wrong example below throws an `InvalidOperationException` with this message:

```text wrap
[FOAM906] Cleanup must return success. Cleanup returned a declared failure of type 'EmptyDraft'. Use an infallible cleanup step that returns 'Ok()'. Do not put fallible work in cleanup. See https://chillicream.com/docs/foam/diagnostics/foam906 or docs/diagnostics/foam906.md in the Foam package.
```

# Why it fires

When a `Finally` cleanup or an explicit `Using` release returns a declared failure instead of `Ok()`, Foam raises `FOAM906`. Cleanup runs even when the body fails, so its failure cannot be returned as the body's result. If the body already returned a failure or threw, Foam throws `CleanupException` with `FOAM917` and keeps `FOAM906` in `InnerException`.

The generator reports [FOAM503](./foam503.md) if a declared composition's cleanup has a nonempty or unknown failure set. The examples below use the public fluent API outside a generated composition. The runtime message reports the failure's C# type name, not its value.

# How to fix it

The hand-written steps on this page use an API that is still [planned](../execution-plans.md).

## `Finally` cleanup returns a failure

The body succeeds, but `FinishDraft` tries to validate the blank draft during cleanup and returns a failure before clearing the buffer.

```csharp
using System.Text;
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

var draft = new StringBuilder(" ");
await new StepExecutor().ExecuteAsync(Ok(draft.ToString()).Finally(new FinishDraft(draft)));

sealed record EmptyDraft;

sealed record FinishDraft(StringBuilder Draft) : IStep<Unit>
{
    private static readonly Plan<FinishDraft, Unit> s_plan = new(
        PlanNode.LeafAsync<FinishDraft, Unit>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<Unit> IStep<Unit>.Plan => s_plan;

    private ValueTask<Result<Unit>> Execute()
    {
        if (string.IsNullOrWhiteSpace(Draft.ToString()))
        {
            return new ValueTask<Result<Unit>>(Error(new EmptyDraft()));
        }

        Draft.Clear();
        return new ValueTask<Result<Unit>>(Ok());
    }
}
```

Validate the draft as part of the body. Cleanup clears the buffer and returns `Ok()` whether or not validation succeeds.

```csharp
using System;
using System.Text;
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

var draft = new StringBuilder(args.Length == 0 ? " " : args[0]);
var result = await new StepExecutor().ExecuteAsync(new ReadDraft(draft).Finally(new ClearDraft(draft)));
Console.WriteLine(result.IsOk ? "Read succeeded." : "Read returned a declared failure.");
Console.WriteLine($"Draft cleared: {draft.Length == 0}");

sealed record EmptyDraft;

sealed record ReadDraft(StringBuilder Draft) : IStep<string>
{
    private static readonly Plan<ReadDraft, string> s_plan = new(
        PlanNode.LeafAsync<ReadDraft, string>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<string> IStep<string>.Plan => s_plan;

    private ValueTask<Result<string>> Execute()
    {
        var text = Draft.ToString();
        Result<string> result = string.IsNullOrWhiteSpace(text) ? Error(new EmptyDraft()) : Ok(text);
        return new ValueTask<Result<string>>(result);
    }
}

sealed record ClearDraft(StringBuilder Draft) : IStep<Unit>
{
    private static readonly Plan<ClearDraft, Unit> s_plan = new(
        PlanNode.LeafAsync<ClearDraft, Unit>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<Unit> IStep<Unit>.Plan => s_plan;

    private ValueTask<Result<Unit>> Execute()
    {
        Draft.Clear();
        return new ValueTask<Result<Unit>>(Ok());
    }
}
```

## An explicit `Using` release returns a failure

The third argument to `Using` is the release callback. Here it tries to validate the draft after the body has already completed. The two-argument overload uses automatic disposal, which cannot return a declared failure.

```csharp
using System.Text;
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

var read = Using(Ok(new StringBuilder(" ")), draft => Ok(draft.ToString()), draft => new FinishDraft(draft));
await new StepExecutor().ExecuteAsync(read);

sealed record EmptyDraft;

sealed record FinishDraft(StringBuilder Draft) : IStep<Unit>
{
    private static readonly Plan<FinishDraft, Unit> s_plan = new(
        PlanNode.LeafAsync<FinishDraft, Unit>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<Unit> IStep<Unit>.Plan => s_plan;

    private ValueTask<Result<Unit>> Execute()
    {
        if (string.IsNullOrWhiteSpace(Draft.ToString()))
        {
            return new ValueTask<Result<Unit>>(Error(new EmptyDraft()));
        }

        Draft.Clear();
        return new ValueTask<Result<Unit>>(Ok());
    }
}
```

Validate the draft in the body callback. The release callback only clears the acquired buffer and returns `Ok()`.

```csharp
using System;
using System.Text;
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

var draft = new StringBuilder(args.Length == 0 ? " " : args[0]);
var read = Using(Ok(draft), buffer => new ReadDraft(buffer), buffer => new ClearDraft(buffer));
var result = await new StepExecutor().ExecuteAsync(read);
Console.WriteLine(result.IsOk ? "Read succeeded." : "Read returned a declared failure.");
Console.WriteLine($"Draft cleared: {draft.Length == 0}");

sealed record EmptyDraft;

sealed record ReadDraft(StringBuilder Draft) : IStep<string>
{
    private static readonly Plan<ReadDraft, string> s_plan = new(
        PlanNode.LeafAsync<ReadDraft, string>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<string> IStep<string>.Plan => s_plan;

    private ValueTask<Result<string>> Execute()
    {
        var text = Draft.ToString();
        Result<string> result = string.IsNullOrWhiteSpace(text) ? Error(new EmptyDraft()) : Ok(text);
        return new ValueTask<Result<string>>(result);
    }
}

sealed record ClearDraft(StringBuilder Draft) : IStep<Unit>
{
    private static readonly Plan<ClearDraft, Unit> s_plan = new(
        PlanNode.LeafAsync<ClearDraft, Unit>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<Unit> IStep<Unit>.Plan => s_plan;

    private ValueTask<Result<Unit>> Execute()
    {
        Draft.Clear();
        return new ValueTask<Result<Unit>>(Ok());
    }
}
```

Both corrected programs complete without `FOAM906`. With no argument, the default draft contains one space. The body returns a declared failure and cleanup removes the space. With an argument containing text other than whitespace, the body succeeds and cleanup clears the buffer.

# What not to do

Do not put validation or other fallible work in cleanup. Do not discard a declared failure just to return `Ok()`. Move the work into the body so the caller can handle its failure, and keep only release work in cleanup.

# Related

- [FOAM503: Fallible cleanup](./foam503.md): a generated composition cannot prove that its cleanup is infallible.
- [FOAM917: Cleanup and body faults](./foam917.md): Foam preserves the fault from the body as well as the cleanup exception.
- [Resources and cleanup](../resources/index.md): use `Using` to own resource lifetime and `Finally` to run cleanup on exit.
