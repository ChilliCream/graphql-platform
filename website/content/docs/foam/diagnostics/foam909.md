---
title: "FOAM909"
metaTitle: "FOAM909: Missing Ok expression - Foam"
description: "Missing Ok expression: what this Foam runtime error means and how to fix it."
---

**Missing Ok expression.** This is a runtime error. Foam throws it while your code runs.

# What you saw

```text wrap
[FOAM909] Step 'ReadStock' at 'ReadStock.cs(12,9)': Cannot update the expression of an 'Ok' node. The replacement expression is null. Pass a non-null expression node to 'Update'. See https://chillicream.com/docs/foam/diagnostics/foam909 or docs/diagnostics/foam909.md in the Foam package.
```

# Why it fires

This error occurs only when handwritten or rewritten plan code calls `Update(null)` on an `Ok` node that already has a child expression. The child supplies the success value, so Foam rejects the update before the plan runs. A node built from a value or a compute function has no child expression, so `Update(null)` returns that node unchanged.

# How to fix it

The hand-written steps on this page use an API that is still [planned](../execution-plans.md).

## The replacement expression is null

The outer `Ok` node takes its success value from `expression`. Passing `null` to `Update` throws `ArgumentNullException` with code `FOAM909`.

```csharp
using System.Threading.Tasks;
using Foam;

var expression = PlanNode.Ok<ReadStock, int>(12);
var ok = PlanNode.Ok(expression, new SourceLocation("ReadStock.cs", 12, 9));
ok.Update(null);

sealed record ReadStock : IStep<int>
{
    private static readonly Plan<ReadStock, int> s_plan = new(
        PlanNode.LeafAsync<ReadStock, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute()
        => new(Flow.Ok(12));
}
```

Pass a non-null expression node with the same root and result types. The updated node uses the replacement, leaving the original node unchanged. Running the updated node prints `18`.

```csharp
using System;
using System.Threading.Tasks;
using Foam;

var expression = PlanNode.Ok<ReadStock, int>(12);
var ok = PlanNode.Ok(expression, new SourceLocation("ReadStock.cs", 12, 9));
var replacement = PlanNode.Ok<ReadStock, int>(18);
var updated = ok.Update(replacement);
Console.WriteLine((await PlanNode.RunAsync(updated, new ReadStock())).Value);

sealed record ReadStock : IStep<int>
{
    private static readonly Plan<ReadStock, int> s_plan = new(
        PlanNode.LeafAsync<ReadStock, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute()
        => new(Flow.Ok(12));
}
```

# Related

- [FOAM914: Incompatible visitor result type](./foam914.md): a visitor returns no node or returns one with a different result type.
- [FOAM916: Replacement target not in plan](./foam916.md): the selected node instance is not in the plan.
