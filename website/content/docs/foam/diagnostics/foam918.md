---
title: "FOAM918"
metaTitle: "FOAM918: Composition call required - Foam"
description: "Composition call required: what this Foam runtime error means and how to fix it."
---

**Composition call required.** This is a runtime error. Foam throws it while your code runs.

# What you saw

```text wrap
[FOAM918] Step 'ConfirmOrder' at 'Program.cs(4,12)': Cannot update the call factory while keeping its callee link. Only a composition call has a callee link. Select a composition call before using this 'Update' overload. See https://chillicream.com/docs/foam/diagnostics/foam918 or docs/diagnostics/foam918.md in the Foam package.
```

# Why it fires

Handwritten plan code or a custom rewrite reaches this error by calling `call.Update(create, parametersRead)` on a call node that is not a composition call. This overload changes the step factory and its declared variable reads while preserving the callee plan link without resolving it. Calls created by `PlanNode.Call` without a plan, `CallAsync`, `Leaf`, or `LeafAsync` have no such link.

# How to fix it

The hand-written steps on this page use an API that is still [planned](../execution-plans.md).

## The call has no callee plan link

This call runs the step directly. Calling the two-argument `Update` throws `InvalidOperationException` even when you pass the original factory and variable reads.

```csharp
using System.Threading.Tasks;
using Foam;

var call = PlanNode.CallAsync<Unit, ConfirmOrder, Unit>(
    static (ref _, _) => new ConfirmOrder(),
    location: new SourceLocation("Program.cs", 4, 12));
call.Update(call.Create, call.ParametersRead);

sealed record ConfirmOrder : IStep<Unit>
{
    private static readonly Plan<ConfirmOrder, Unit> s_plan = new(
        PlanNode.LeafAsync<ConfirmOrder, Unit>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<Unit> IStep<Unit>.Plan => s_plan;

    private ValueTask<Result<Unit>> Execute() => new(Flow.Ok());
}
```

Select a composition call before applying this overload. Here `PlanNode.Call` takes a concrete callee plan to create a composition call. The overload also works for a composition call with a lazy shared plan. This program prints `True` because the updated call keeps the original link and runs successfully.

```csharp
using System;
using System.Threading.Tasks;
using Foam;

var callee = PlanNode.Ok<ConfirmOrder, Unit>(default(Unit));
var call = PlanNode.Call<Unit, ConfirmOrder, Unit>(
    static (ref _, _) => new ConfirmOrder(), plan: callee);
var updated = call.Update(static (ref _, _) => new ConfirmOrder(), call.ParametersRead);
var result = await PlanNode.RunAsync(updated, default(Unit));
Console.WriteLine(ReferenceEquals(updated.Plan, callee) && result.IsOk);

sealed record ConfirmOrder : IStep<Unit>
{
    private static readonly Plan<ConfirmOrder, Unit> s_plan = new(
        PlanNode.LeafAsync<ConfirmOrder, Unit>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<Unit> IStep<Unit>.Plan => s_plan;

    private ValueTask<Result<Unit>> Execute() => new(Flow.Ok());
}
```

If the call should still run the step directly, build a replacement call node with the new factory and no callee plan instead.

# Related

- [FOAM910: Missing callee plan](./foam910.md): a composition call has a link, but its plan factory returns no plan.
