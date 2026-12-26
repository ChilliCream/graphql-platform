---
title: "FOAM916"
metaTitle: "FOAM916: Replacement target not in plan - Foam"
description: "Replacement target not in plan: what this Foam runtime error means and how to fix it."
---

**Replacement target not in plan.** This is a runtime error. Foam throws it while your code runs.

# What you saw

```text wrap
[FOAM916] Step 'NumberStep' at 'NumberStep.cs(12,9)': The 'Ok' node was not found by reference. The selected plan does not contain the supplied 'node' instance. Select a node instance from the plan you are rewriting. See https://chillicream.com/docs/foam/diagnostics/foam916 or docs/diagnostics/foam916.md in the Foam package.
```

# Why it fires

`plan.Replace(node, replacement)` finds the target by reference, starting at `plan.Root`. If that exact instance is not reachable, Foam throws `ArgumentException` rather than guessing which node to replace. A separately constructed node can look identical, and a node that was present before a rewrite may no longer be reachable in the new plan.

# How to fix it

The direct plan runs and hand-written steps on this page use an API that is still [planned](../execution-plans.md).

## The target is not reachable from the plan root

These two `Ok` nodes have the same type, value, and location, but only `root` belongs to the plan. Passing `lookalike` as the target throws FOAM916.

```csharp
using System.Threading.Tasks;
using Foam;

var location = new SourceLocation("NumberStep.cs", 12, 9);
var root = PlanNode.Ok<NumberStep, int>(4, location);
var plan = new Plan<NumberStep, int>(root);
var lookalike = PlanNode.Ok<NumberStep, int>(4, location);
var replacement = PlanNode.Ok<NumberStep, int>(8);
plan.Replace(lookalike, replacement);

sealed record NumberStep : IStep<int>
{
    private static readonly Plan<NumberStep, int> s_plan = new(
        PlanNode.LeafAsync<NumberStep, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute()
        => new(Flow.Ok(4));
}
```

Pass the target instance from the plan you are rewriting. For a generated step, start at its static `Plan.Root` and follow the children if you want to replace a child node. Here the target is the root itself. The replacement is a new node. The original plan is unchanged, and running the rewritten plan prints `8`.

```csharp
using System;
using System.Threading.Tasks;
using Foam;

var location = new SourceLocation("NumberStep.cs", 12, 9);
var root = PlanNode.Ok<NumberStep, int>(4, location);
var plan = new Plan<NumberStep, int>(root);
var replacement = PlanNode.Ok<NumberStep, int>(8);
var rewritten = plan.Replace(plan.Root, replacement);
Console.WriteLine((await StepRuntime.Default.RunAsync(rewritten, new NumberStep(), default)).Value);

sealed record NumberStep : IStep<int>
{
    private static readonly Plan<NumberStep, int> s_plan = new(
        PlanNode.LeafAsync<NumberStep, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute()
        => new(Flow.Ok(4));
}
```

# Related

- [FOAM914: Incompatible visitor result type](./foam914.md): the replacement does not preserve the node's result type.
- [FOAM915: Incompatible visitor node type](./foam915.md): the replacement is not assignable to the required node type.
- [FOAM921: Direct variable replacement](./foam921.md): `Replace` rejects a binding variable before looking for it in the plan.
