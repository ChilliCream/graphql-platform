---
title: "FOAM901"
metaTitle: "FOAM901: Uninitialized outcome - Foam"
description: "Uninitialized outcome: what this Foam runtime error means and how to fix it."
---

**Uninitialized outcome.** This is a runtime error. Foam throws it while your code runs.

# What you saw

Both incorrect examples throw an `InvalidOperationException` with this message:

```text wrap
[FOAM901] Cannot use an uninitialized outcome. The result or failure is in its default state. Use 'Ok' or 'Error' to construct an outcome. See https://chillicream.com/docs/foam/diagnostics/foam901 or docs/diagnostics/foam901.md in the Foam package.
```

# Why it fires

A default `Result<T>` is neither a success nor a declared failure, and a default `Failure` has no error or declared type. Foam throws when an operation needs one of those outcomes but gets the default struct instead.

# How to fix it

Run each example separately as `Program.cs` in a console project that references Foam. The hand-written steps on this page use an API that is still [planned](../execution-plans.md).

## A result is left in its default state

The lookup returns a default result. Reading `IsOk`, `Value`, or `Error` on that result throws FOAM901.

```csharp
using System;
using System.Threading.Tasks;
using Foam;

var result = await new StepExecutor().ExecuteAsync(new FindInvoice());
Console.WriteLine(result.IsOk ? "Invoice found." : "Invoice not found.");

internal sealed record FindInvoice : IStep<string>
{
    private static readonly Plan<FindInvoice, string> s_plan = new(
        PlanNode.LeafAsync<FindInvoice, string>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<string> IStep<string>.Plan => s_plan;

    private ValueTask<Result<string>> Execute()
        => ValueTask.FromResult(default(Result<string>));
}
```

Return `Ok` when the lookup succeeds, or `Error` with a declared error when it fails. This lookup succeeds and prints `Invoice found.`.

```csharp
using System;
using System.Threading.Tasks;
using Foam;

var result = await new StepExecutor().ExecuteAsync(new FindInvoice());
Console.WriteLine(result.IsOk ? "Invoice found." : "Invoice not found.");

internal sealed record FindInvoice : IStep<string>
{
    private static readonly Plan<FindInvoice, string> s_plan = new(
        PlanNode.LeafAsync<FindInvoice, string>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<string> IStep<string>.Plan => s_plan;

    private ValueTask<Result<string>> Execute()
        => ValueTask.FromResult(Flow.Ok("INV-42"));
}
```

## A failure is left in its default state

Converting a default `Failure` to `Result<T>` throws FOAM901. Reading `Value` or `Type` directly on that failure also throws.

```csharp
using System;
using Foam;

Failure failure = default;
Result<string> result = failure;
Console.WriteLine(result.IsOk ? "Invoice found." : "Invoice not found.");
```

Construct the failure with `Error` and a concrete error. The result is now a valid declared failure, and the program prints `Invoice not found.` without throwing.

```csharp
using System;
using Foam;

Failure failure = Flow.Error(new InvoiceNotFound());
Result<string> result = failure;
Console.WriteLine(result.IsOk ? "Invoice found." : "Invoice not found.");

internal sealed record InvoiceNotFound;
```

# Related

- [FOAM902: Value read on failure](./foam902.md): reading `Value` on a result that carries a declared failure reports FOAM902 instead.
- [FOAM903: Failure read on success](./foam903.md): reading `Error` on a successful result reports FOAM903 instead.
- [Run a step on its own](../running-steps.md#run-a-step-in-a-script-or-a-test): inspect a result after `ExecuteAsync`.
