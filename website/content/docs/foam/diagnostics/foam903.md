---
title: "FOAM903"
metaTitle: "FOAM903: Failure read on success - Foam"
description: "Failure read on success: what this Foam runtime error means and how to fix it."
---

**Failure read on success.** This is a runtime error. Foam throws it while your code runs.

# What you saw

```text wrap
[FOAM903] Cannot read 'Result<T>.Error'. The result is a success. Check 'IsOk' before reading 'Error'. Use 'Value' on the success path. See https://chillicream.com/docs/foam/diagnostics/foam903 or docs/diagnostics/foam903.md in the Foam package.
```

# Why it fires

A successful `Result<T>` carries a value, not a declared failure. Reading `Error` when `IsOk` is `true` throws `InvalidOperationException`.

# How to fix it

Run each example separately as `Program.cs` in a console project that references Foam and its generator.

## The caller reads `Error` after a step succeeds

The lookup succeeds, but the caller reads `Error` without checking the result.

```csharp
using System;
using Foam;
using static Foam.Flow;
using static Steps;

IStep<string> lookup = FindInvoiceReference(1);
var result = await new StepExecutor().ExecuteAsync(lookup);
Console.WriteLine(result.Error.Type);

internal sealed record InvoiceNotFound;

[Step]
internal sealed partial record FindInvoiceReference(int Id)
{
    private Result<string> Execute() => Id == 1 ? Ok("INV-1042") : Error(new InvoiceNotFound());
}
```

Check `IsOk` first. Read `Value` on success and `Error` on the failure path. With no arguments, the corrected program prints `INV-1042` and exits normally. Pass `--missing` to try the failure path, which prints `Invoice not found.`

```csharp
using System;
using Foam;
using static Foam.Flow;
using static Steps;

IStep<string> lookup = FindInvoiceReference(args.Length == 0 ? 1 : 2);
var result = await new StepExecutor().ExecuteAsync(lookup);
if (result.IsOk)
{
    Console.WriteLine(result.Value);
}
else if (result.Error.Value is InvoiceNotFound)
{
    Console.WriteLine("Invoice not found.");
}

internal sealed record InvoiceNotFound;

[Step]
internal sealed partial record FindInvoiceReference(int Id)
{
    private Result<string> Execute() => Id == 1 ? Ok("INV-1042") : Error(new InvoiceNotFound());
}
```

# Related

- [FOAM901: Uninitialized outcome](./foam901.md): reading `Error` on a default result reports FOAM901 instead.
- [FOAM902: Value read on failure](./foam902.md): reading `Value` on a failed result reports FOAM902.
- [Run a step on its own](../running-steps.md#run-a-step-in-a-script-or-a-test): inspect both outcomes after `ExecuteAsync`.
