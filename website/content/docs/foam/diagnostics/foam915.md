---
title: "FOAM915"
metaTitle: "FOAM915: Incompatible visitor node type - Foam"
description: "Incompatible visitor node type: what this Foam runtime error means and how to fix it."
---

**Incompatible visitor node type.** This is a runtime error. Foam throws it while your code runs.

# What you saw

Replacing the root of the generated `Price` plan reports:

```text wrap
[FOAM915] Step 'Price' at 'Program.cs(20,25)': Cannot replace the 'Call' node. The replacement is 'Foam.OkNode<Foam.IStep<int>, int>'. Return a node assignable to 'Foam.PlanNode<Price, int>'. See https://chillicream.com/docs/foam/diagnostics/foam915 or docs/diagnostics/foam915.md in the Foam package.
```

Replacing a continuation with an `Ok` node reports:

```text wrap
[FOAM915] At 'Pricing.cs(12,8)': Cannot replace the 'Lambda' node. The replacement is 'Foam.OkNode<Price, int>'. Return a node assignable to 'Foam.LambdaNode<Price, int, int>'. See https://chillicream.com/docs/foam/diagnostics/foam915 or docs/diagnostics/foam915.md in the Foam package.
```

# Why it fires

`PlanVisitor.VisitAndConvert<TNode>` checks that the replacement has the same result type as the original node, then checks that it is assignable to `TNode`. A matching result type is not enough: Foam needs a node compatible with the type required at that position, whether it is the plan root, a linked callee root, or a child. The message uses C# type names and reports the original node's concrete step type and source location when available.

# How to fix it

The direct plan runs on this page use an API that is still [planned](../execution-plans.md).

## The replacement uses a different root type

Both nodes return `int`, but `Price.Plan` needs a `PlanNode<Price, int>` at its root. Even though `Price` implements `IStep<int>`, a node built for `IStep<int>` is not assignable to that type. `Replace` uses a visitor to check the replacement before returning the rewritten plan.

```csharp
using System;
using Foam;

var plan = Price.Plan;
var replacement = PlanNode.Ok<IStep<int>, int>(2);

try
{
    _ = plan.Replace(plan.Root, replacement);
    throw new InvalidOperationException("Expected the rewrite to fail.");
}
catch (ArgumentException error)
{
    Console.WriteLine(error.Message);
}

[Step]
public sealed partial record Price
{
    private Result<int> Execute() => Flow.Ok(1);
}
```

Build the replacement for `Price`. The root accepts a different kind of executable node as long as it has the expected root and result types. The corrected program prints `2`.

```csharp
using System;
using Foam;
using static Steps;

var plan = Price.Plan;
var replacement = PlanNode.Ok<Price, int>(2);
var rewritten = plan.Replace(plan.Root, replacement);
Console.WriteLine((await StepRuntime.Default.RunAsync(rewritten, Price(), default)).Value);

[Step]
public sealed partial record Price
{
    private Result<int> Execute() => Flow.Ok(1);
}
```

## The replacement does not fit a typed child position

A `Then` continuation must be a lambda so it can bind the source value to a parameter. This visitor returns an `Ok` node with the same result type, but `Ok` has no parameter. The same rule applies to other typed positions, such as a lambda's `ParameterNode<TArgument>`.

```csharp
using System;
using Foam;

var source = PlanNode.Ok<Price, int>(1);
var parameter = PlanNode.Parameter<int>("price");
var continuation = PlanNode.Lambda(parameter, source, new("Pricing.cs", 12, 8));
var plan = new Plan<Price, int>(PlanNode.Then(source, continuation));

try
{
    _ = plan.Rewrite(new ReplaceContinuation());
    throw new InvalidOperationException("Expected the rewrite to fail.");
}
catch (ArgumentException error)
{
    Console.WriteLine(error.Message);
}

sealed class ReplaceContinuation : PlanVisitor
{
    protected override PlanNode VisitLambda<TRoot, TArgument, TResult>(
        LambdaNode<TRoot, TArgument, TResult> node)
        => PlanNode.Ok<TRoot, TResult>(default(TResult)!);
}

[Step]
public sealed partial record Price
{
    private Result<int> Execute() => Flow.Ok(1);
}
```

Use `Update` to return a lambda with the existing parameter and the new body. The corrected program runs the rewritten continuation and prints `0`, the default `int` value.

```csharp
using System;
using Foam;
using static Steps;

var source = PlanNode.Ok<Price, int>(1);
var parameter = PlanNode.Parameter<int>("price");
var continuation = PlanNode.Lambda(parameter, source, new("Pricing.cs", 12, 8));
var plan = new Plan<Price, int>(PlanNode.Then(source, continuation));
var rewritten = plan.Rewrite(new ReplaceContinuation());
Console.WriteLine((await StepRuntime.Default.RunAsync(rewritten, Price(), default)).Value);

sealed class ReplaceContinuation : PlanVisitor
{
    protected override PlanNode VisitLambda<TRoot, TArgument, TResult>(
        LambdaNode<TRoot, TArgument, TResult> node)
        => node.Update(node.Parameter, PlanNode.Ok<TRoot, TResult>(default(TResult)!));
}

[Step]
public sealed partial record Price
{
    private Result<int> Execute() => Flow.Ok(1);
}
```

# Related

- [FOAM914: Incompatible visitor result type](./foam914.md): the replacement is missing or returns a different result type.
- [FOAM916: Replacement target not in plan](./foam916.md): the target node is not in the plan being rewritten.
