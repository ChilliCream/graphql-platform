---
title: "FOAM921"
metaTitle: "FOAM921: Direct variable replacement - Foam"
description: "Direct variable replacement: what this Foam runtime error means and how to fix it."
---

**Direct variable replacement.** This is a runtime error. Foam throws it while your code runs.

# What you saw

```text wrap
[FOAM921] At 'PlaceOrder.cs(14,9)': Cannot replace a plan variable directly. The supplied 'node' is the binding identity for 'quantity'. Replace the lambda and its variable readers together. See https://chillicream.com/docs/foam/diagnostics/foam921 or docs/diagnostics/foam921.md in the Foam package.
```

# Why it fires

When you edit a handwritten or generated plan, `plan.Replace(node, replacement)` throws `ArgumentException` if you pass a `ParameterNode` as the target and both arguments are non-null. The check runs before Foam looks for the target, so even a variable from another plan raises FOAM921. A reader uses the exact variable instance that its lambda binds, and replacing the variable alone would leave existing readers pointing to the old instance.

# How to fix it

The direct plan runs and hand-written steps on this page use an API that is still [planned](../execution-plans.md).

## The replacement targets a variable

The continuation binds `quantity`, and its `Ok` node reads that variable from the scope. Passing `quantity` as the target throws FOAM921 even though the replacement is also an `int` variable.

```csharp
using System.Threading.Tasks;
using Foam;

var quantity = PlanNode.Parameter<int>("quantity", new SourceLocation("PlaceOrder.cs", 14, 9));
var source = PlanNode.Ok<PlaceOrder, int>((ref order, _) => order.Quantity);
var read = PlanNode.Ok<PlaceOrder, int>((ref _, scope) => scope.Get(quantity), parametersRead: [quantity]);
var continuation = PlanNode.Lambda(quantity, read);
var root = PlanNode.Then(source, continuation);
var plan = new Plan<PlaceOrder, int>(root);

var packedQuantity = PlanNode.Parameter<int>("packedQuantity");
plan.Replace(quantity, packedQuantity);

sealed record PlaceOrder(int Quantity) : IStep<int>
{
    private static readonly Plan<PlaceOrder, int> s_plan = new(
        PlanNode.LeafAsync<PlaceOrder, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute()
        => new(Flow.Ok(Quantity));
}
```

Target the original continuation instead. Build its replacement with the new variable and rebuild each reader to use that same instance in both `scope.Get` and `parametersRead`. The original plan still returns `4`, and the rewritten plan adds one extra item and returns `5`.

```csharp
using System;
using System.Threading.Tasks;
using Foam;

var quantity = PlanNode.Parameter<int>("quantity", new SourceLocation("PlaceOrder.cs", 14, 9));
var source = PlanNode.Ok<PlaceOrder, int>((ref order, _) => order.Quantity);
var read = PlanNode.Ok<PlaceOrder, int>((ref _, scope) => scope.Get(quantity), parametersRead: [quantity]);
var continuation = PlanNode.Lambda(quantity, read);
var root = PlanNode.Then(source, continuation);
var plan = new Plan<PlaceOrder, int>(root);

var packedQuantity = PlanNode.Parameter<int>("packedQuantity");
var readPacked = PlanNode.Ok<PlaceOrder, int>(
    (ref _, scope) => scope.Get(packedQuantity) + 1, parametersRead: [packedQuantity]);
var rewritten = plan.Replace(continuation, continuation.Update(packedQuantity, readPacked));
var order = new PlaceOrder(4);
Console.WriteLine((await StepRuntime.Default.RunAsync(plan, order, default)).Value);
Console.WriteLine((await StepRuntime.Default.RunAsync(rewritten, order, default)).Value);

sealed record PlaceOrder(int Quantity) : IStep<int>
{
    private static readonly Plan<PlaceOrder, int> s_plan = new(
        PlanNode.LeafAsync<PlaceOrder, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute()
        => new(Flow.Ok(Quantity));
}
```

# What not to do

Do not change only the lambda parameter or the reader's `parametersRead` list. Neither change retargets the `scope.Get` call, and a new variable with the same name and type is still a different instance.

If the lambda binds a different variable from the one listed in `parametersRead`, rebuilding the plan fails with FOAM920. If you change both the binding and `parametersRead` but leave `scope.Get` reading the old variable, the plan builds and fails with FOAM919 when it runs.

# Related

- [FOAM916: Replacement target not in plan](./foam916.md): the selected node instance is not in the plan.
- [FOAM914: Incompatible visitor result type](./foam914.md): the replacement does not preserve the node's result type.
- [FOAM915: Incompatible visitor node type](./foam915.md): the replacement is not assignable to the required node type.
- [FOAM920: Plan has unbound variable reads](./foam920.md): a declared read has no matching binding when the plan is built.
- [Runtime diagnostic catalog](./index.md#runtime-errors): see FOAM919 for an unbound variable read at run time.
