---
title: "FOAM910"
metaTitle: "FOAM910: Missing callee plan - Foam"
description: "Missing callee plan: what this Foam runtime error means and how to fix it."
---

**Missing callee plan.** This is a runtime error. Foam throws it while your code runs.

# What you saw

```text wrap
[FOAM910] Step 'Confirm' at 'Program.cs(6,12)': Cannot resolve the composition call. The callee's plan factory returned null. Return the callee's shared plan root from the plan factory. See https://chillicream.com/docs/foam/diagnostics/foam910 or docs/diagnostics/foam910.md in the Foam package.
```

# Why it fires

A composition call resolves its plan factory lazily, when execution or inspection first needs the linked plan. If the factory returns `null`, Foam has no callee plan to run or inspect and throws `InvalidOperationException`. This can occur with a hand-built link using the public `PlanNode.Call` factory overload; generated calls link the callee's shared plan root.

# How to fix it

The direct plan runs on this page use an API that is still [planned](../execution-plans.md).

## The callee's plan factory returns null

The call below is created successfully, but `RunAsync` needs its callee plan and reports FOAM910. Reading `call.Plan`, visiting the link during a rewrite, or calling `call.Update` with a replacement plan can expose the same bad factory without running the plan.

```csharp
using System;
using System.Collections;
using Foam;
using static Foam.Flow;
using static Steps;

var call =
    PlanNode.Call<Unit, Confirm, Unit>(
        static (ref _, _) => Confirm(),
        plan: static () => null!,
        location: new SourceLocation("Program.cs", 6, 12));

try
{
    await PlanNode.RunAsync(call, default(Unit));
}
catch (InvalidOperationException error)
{
    Console.WriteLine(error.GetType());
    Console.WriteLine(error.Message);
    foreach (DictionaryEntry entry in error.Data)
    {
        Console.WriteLine($"{entry.Key} = {entry.Value}");
    }

    Console.WriteLine($"HelpLink = {error.HelpLink}");
}

[Step]
public sealed partial record Confirm
{
    private IStep<Unit> Execute() => Ok();
}
```

Return `Confirm.Plan.Root` from the factory. This is the same shared root that a generated composition call uses. The corrected program prints `True`.

```csharp
using System;
using Foam;
using static Foam.Flow;
using static Steps;

var call =
    PlanNode.Call<Unit, Confirm, Unit>(
        static (ref _, _) => Confirm(),
        plan: static () => Confirm.Plan.Root,
        location: new SourceLocation("Program.cs", 5, 12));

var result = await PlanNode.RunAsync(call, default(Unit));
Console.WriteLine(result.IsOk);

[Step]
public sealed partial record Confirm
{
    private IStep<Unit> Execute() => Ok();
}
```

# Related

- [FOAM918: Composition call required](./foam918.md): the `Update` overload that keeps a callee link requires a composition call.
