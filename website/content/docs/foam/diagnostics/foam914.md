---
title: "FOAM914"
metaTitle: "FOAM914: Incompatible visitor result type - Foam"
description: "Incompatible visitor result type: what this Foam runtime error means and how to fix it."
---

**Incompatible visitor result type.** This is a runtime error. Foam throws it while your code runs.

# What you saw

If the visitor returns no node:

```text wrap
[FOAM914] Step 'ReadCount' at 'Program.cs(8,37)': Cannot replace the result of the 'Ok' node. The visitor returned no node. Return a node with result type 'int'. See https://chillicream.com/docs/foam/diagnostics/foam914 or docs/diagnostics/foam914.md in the Foam package.
```

If the replacement returns a different type:

```text wrap
[FOAM914] Step 'ReadCount' at 'Program.cs(9,37)': Cannot replace the result of the 'Ok' node. The replacement returns 'string'. Return a node with result type 'int'. See https://chillicream.com/docs/foam/diagnostics/foam914 or docs/diagnostics/foam914.md in the Foam package.
```

# Why it fires

Each position in the plan requires a node with exactly the original result type. Foam rejects a null visitor result or a replacement with a different result type before the rewritten plan can run. `Plan.Replace` also checks the result type of a supplied replacement.

# How to fix it

Run each example separately as `Program.cs`. The direct plan runs on this page use an API that is still [planned](../execution-plans.md).

## The visitor returns no node

This override returns `null` when Foam visits the `Ok` node:

```csharp
using Foam;

_ = ReadCount.Plan.Rewrite(new MissingNode());

[Step]
public sealed partial record ReadCount
{
    private IStep<int> Execute() => Flow.Ok(4);
}

sealed class MissingNode : PlanVisitor
{
    protected override PlanNode VisitOk<TRoot, TResult>(OkNode<TRoot, TResult> node)
        => null!;
}
```

If you do not need to change the node, return the base visitor's result to preserve its type and continue visiting its children. The rewritten plan prints `4`.

```csharp
using System;
using Foam;
using static Steps;

var rewritten = ReadCount.Plan.Rewrite(new KeepNode());
Console.WriteLine((await StepRuntime.Default.RunAsync(rewritten, ReadCount(), default)).Value);

[Step]
public sealed partial record ReadCount
{
    private IStep<int> Execute() => Flow.Ok(4);
}

sealed class KeepNode : PlanVisitor
{
    protected override PlanNode VisitOk<TRoot, TResult>(OkNode<TRoot, TResult> node)
        => base.VisitOk(node);
}
```

## The replacement has a different result type

The plan expects an `int`, but this replacement produces a `string`. A visitor that returns the same replacement for this node also raises FOAM914.

```csharp
using Foam;

var plan = ReadCount.Plan;
_ = plan.Replace(plan.Root, PlanNode.Ok<ReadCount, string>("four"));

[Step]
public sealed partial record ReadCount
{
    private IStep<int> Execute() => Flow.Ok(4);
}
```

Supply a replacement that produces an `int` and fits the same plan position. The rewritten plan prints `5`.

```csharp
using System;
using Foam;
using static Steps;

var plan = ReadCount.Plan;
var replacement = PlanNode.Ok<ReadCount, int>(5, plan.Root.Location);
var rewritten = plan.Replace(plan.Root, replacement);
Console.WriteLine((await StepRuntime.Default.RunAsync(rewritten, ReadCount(), default)).Value);

[Step]
public sealed partial record ReadCount
{
    private IStep<int> Execute() => Flow.Ok(4);
}
```

# Related

- [FOAM915: Incompatible visitor node type](./foam915.md): the result type matches, but the replacement does not fit the required node type.
- [FOAM916: Replacement target not in plan](./foam916.md): the plan does not contain the selected node instance.
