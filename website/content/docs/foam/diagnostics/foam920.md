---
title: "FOAM920"
metaTitle: "FOAM920: Plan has unbound variable reads - Foam"
description: "Plan has unbound variable reads: what this Foam runtime error means and how to fix it."
---

**Plan has unbound variable reads.** This is a runtime error. Foam throws it while your code runs.

# What you saw

```text wrap
[FOAM920] Step 'ReadStock' at 'ReadStock.cs(9,9)': Cannot build the plan. The plan reads unbound variables: variable 'stock' at 'ReadStock.cs(8,13)' is read by the 'Ok' node at 'ReadStock.cs(9,9)'. Keep each reader within the lambda that binds its variable. See https://chillicream.com/docs/foam/diagnostics/foam920 or docs/diagnostics/foam920.md in the Foam package.
```

A rewrite that moves a read behind a recursive link reports the same diagnostic with different guidance. For example:

```text wrap
[FOAM920] Step 'Countdown': Cannot build the plan. The plan reads unbound variables: variable 'callerValue' is read by the 'Ok' node. Pass the value through the step's inputs. A recursive call does not pass the caller's variables. See https://chillicream.com/docs/foam/diagnostics/foam920 or docs/diagnostics/foam920.md in the Foam package.
```

# Why it fires

Foam raises this error when you build a plan by hand or rebuild one through `Rewrite` or `Replace` and a declared variable read has no enclosing lambda that binds it. The lambda must bind the same `ParameterNode` instance that the reader uses, not just one with the same name and type. The check includes reads in a linked callee whose tree was supplied directly or rewritten into the caller's plan, but it does not resolve unchanged lazy links to shared callee plans.

A recursive link enters the callee with an empty scope. If a rewrite leaves a read in that callee but its binding is outside the link, Foam rejects the rewritten plan. This also applies when a rewrite replaces a back edge with a recursive link. When relinking a cycle, Foam prefers to cut a call whose callee does not need the caller's variables, so the concrete calls that remain can still pass those variables. A rewrite that changes the callee of a shared link makes it a concrete call that passes the caller's scope.

# How to fix it

The direct plan runs and hand-written steps on this page use an API that is still [planned](../execution-plans.md).

## A callee on a cycle reads a caller variable

For example, a caller can bind `callerValue` around a call into a cycle. If a replacement inside the cycle reads `callerValue`, that binding at the outer call is not enough: a later call can reach the reader through a recursive link with an empty scope. Foam reports FOAM920 when rebuilding the plan if the read cannot be kept within its binding.

Pass the value through the step's inputs. Read it from the caller's scope in the call factory, store it in the step, and read it from that step in the callee plan. If the callee recurses, pass the value along in each recursive call. Do not read the caller's `ParameterNode` from inside the recursive callee.

## A plan uses a reader without its enclosing lambda

This `Ok` node declares that it reads `stock`. Making the reader the plan root leaves the variable unbound. The same thing happens if you take a generated reader out of the lambda that binds it and use it as a new root.

```csharp
using System.Threading.Tasks;
using Foam;

var stock = PlanNode.Parameter<int>("stock", new("ReadStock.cs", 8, 13));
var reader = PlanNode.Ok<ReadStock, int>((ref _, scope) => scope.Get(stock),
    location: new("ReadStock.cs", 9, 9), parametersRead: [stock]);
var plan = new Plan<ReadStock, int>(reader);

sealed record ReadStock : IStep<int>
{
    private static readonly Plan<ReadStock, int> s_plan = new(
        PlanNode.LeafAsync<ReadStock, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute() => new(Flow.Ok(12));
}
```

Keep the reader inside the lambda that binds `stock`. Here `Map` passes its source result to that lambda.

```csharp
using System;
using System.Threading.Tasks;
using Foam;

var stock = PlanNode.Parameter<int>("stock", new("ReadStock.cs", 8, 13));
var reader = PlanNode.Ok<ReadStock, int>((ref _, scope) => scope.Get(stock),
    location: new("ReadStock.cs", 9, 9), parametersRead: [stock]);
var source = PlanNode.Ok<ReadStock, int>(12);
var plan = new Plan<ReadStock, int>(PlanNode.Map(source, PlanNode.Lambda(stock, reader)));
Console.WriteLine((await StepRuntime.Default.RunAsync(plan, new ReadStock(), default)).Value);

sealed record ReadStock : IStep<int>
{
    private static readonly Plan<ReadStock, int> s_plan = new(
        PlanNode.LeafAsync<ReadStock, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute() => new(Flow.Ok(12));
}
```

## A rewrite changes a binding but keeps its old reader

The original plan binds `stock`. The replacement lambda binds a different instance and leaves the old reader in place.

```csharp
using System.Threading.Tasks;
using Foam;

var stock = PlanNode.Parameter<int>("stock");
var reader = PlanNode.Ok<ReadStock, int>((ref _, scope) => scope.Get(stock), parametersRead: [stock]);
var selector = PlanNode.Lambda(stock, reader);
var source = PlanNode.Ok<ReadStock, int>(12);
var plan = new Plan<ReadStock, int>(PlanNode.Map(source, selector));

var replacementStock = PlanNode.Parameter<int>("stock");
plan.Replace(selector, selector.Update(replacementStock, reader));

sealed record ReadStock : IStep<int>
{
    private static readonly Plan<ReadStock, int> s_plan = new(
        PlanNode.LeafAsync<ReadStock, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute() => new(Flow.Ok(12));
}
```

When a rewrite needs a new binding instance, update both the reader function and its declared reads to use that instance.

```csharp
using System;
using System.Threading.Tasks;
using Foam;

var stock = PlanNode.Parameter<int>("stock");
var reader = PlanNode.Ok<ReadStock, int>((ref _, scope) => scope.Get(stock), parametersRead: [stock]);
var selector = PlanNode.Lambda(stock, reader);
var source = PlanNode.Ok<ReadStock, int>(12);
var plan = new Plan<ReadStock, int>(PlanNode.Map(source, selector));

var replacementStock = PlanNode.Parameter<int>("stock");
var replacementReader = PlanNode.Ok<ReadStock, int>(
    (ref _, scope) => scope.Get(replacementStock), parametersRead: [replacementStock]);
var rewritten = plan.Replace(selector, selector.Update(replacementStock, replacementReader));
Console.WriteLine((await StepRuntime.Default.RunAsync(rewritten, new ReadStock(), default)).Value);

sealed record ReadStock : IStep<int>
{
    private static readonly Plan<ReadStock, int> s_plan = new(
        PlanNode.LeafAsync<ReadStock, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute() => new(Flow.Ok(12));
}
```

## A linked callee reads a variable the caller does not bind

The call links directly to a callee tree that reads `stock` from the caller's scope. The caller does not bind it.

```csharp
using System.Threading.Tasks;
using Foam;

var stock = PlanNode.Parameter<int>("stock");
var callee = PlanNode.Ok<StockLookup, int>((ref _, scope) => scope.Get(stock), parametersRead: [stock]);
var call = PlanNode.Call<ReadStock, StockLookup, int>(static (ref _, _) => new StockLookup(), callee);
var plan = new Plan<ReadStock, int>(call);

sealed record ReadStock : IStep<int>
{
    private static readonly Plan<ReadStock, int> s_plan = new(
        PlanNode.LeafAsync<ReadStock, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute() => new(Flow.Ok(12));
}

sealed record StockLookup : IStep<int>
{
    private static readonly Plan<StockLookup, int> s_plan = new(
        PlanNode.LeafAsync<StockLookup, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute() => new(Flow.Ok(0));
}
```

Keep the call inside the lambda that supplies the callee's variable.

```csharp
using System;
using System.Threading.Tasks;
using Foam;

var stock = PlanNode.Parameter<int>("stock");
var callee = PlanNode.Ok<StockLookup, int>((ref _, scope) => scope.Get(stock), parametersRead: [stock]);
var call = PlanNode.Call<ReadStock, StockLookup, int>(static (ref _, _) => new StockLookup(), callee);
var source = PlanNode.Ok<ReadStock, int>(12);
var plan = new Plan<ReadStock, int>(PlanNode.Then(source, PlanNode.Lambda(stock, call)));
Console.WriteLine((await StepRuntime.Default.RunAsync(plan, new ReadStock(), default)).Value);

sealed record ReadStock : IStep<int>
{
    private static readonly Plan<ReadStock, int> s_plan = new(
        PlanNode.LeafAsync<ReadStock, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute() => new(Flow.Ok(12));
}

sealed record StockLookup : IStep<int>
{
    private static readonly Plan<StockLookup, int> s_plan = new(
        PlanNode.LeafAsync<StockLookup, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute() => new(Flow.Ok(0));
}
```

# What not to do

Do not remove a variable from `parametersRead` while the function still calls `scope.Get` for it. That hides the read from plan construction, but an unbound read during execution raises [FOAM919](./foam919.md).

# Related

- [FOAM919: Unbound variable read](./foam919.md): `scope.Get` encounters a missing binding during execution.
- [FOAM921: Direct variable replacement](./foam921.md): `Replace` rejects attempts to target a binding variable directly.
- [FOAM916: Replacement target not in plan](./foam916.md): the target node instance is not in the plan being rewritten.
