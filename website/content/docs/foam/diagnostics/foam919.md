---
title: "FOAM919"
metaTitle: "FOAM919: Unbound variable read - Foam"
description: "Unbound variable read: what this Foam runtime error means and how to fix it."
---

**Unbound variable read.** This is a runtime error. Foam throws it while your code runs.

# What you saw

```text wrap
[FOAM919] At 'StockWorkflow.cs(12,9)': Cannot read a plan variable. The variable 'available' is not bound in this scope. Keep the read within the lambda that binds this variable. See https://chillicream.com/docs/foam/diagnostics/foam919 or docs/diagnostics/foam919.md in the Foam package.
```

# Why it fires

Foam throws `InvalidOperationException` when `Scope.Get` cannot find a binding for the exact `ParameterNode` instance it was given. In handwritten or rewritten plan code, this can happen when a read uses the wrong scope or runs outside its binding lambda, including when plan validation could not see the read. If Foam can see a declared unbound read when it builds a `Plan`, it reports FOAM920 before execution instead.

# How to fix it

The direct plan runs on this page use an API that is still [planned](../execution-plans.md).

## The read uses an empty or unrelated scope

Creating a parameter names a variable but does not bind it. The default `Scope` has no bindings.

```csharp
using Foam;

var available = PlanNode.Parameter<int>("available", new("StockWorkflow.cs", 12, 9));
default(Scope).Get(available);
```

Read from the scope Foam passes to the node. Here `Then` binds `available` to the source result before it runs the lambda body.

```csharp
using System;
using Foam;

const int stockCount = 12;
var available = PlanNode.Parameter<int>("available", new("StockWorkflow.cs", 12, 9));
var read = PlanNode.Ok<Unit, int>((ref _, scope) => scope.Get(available),
    parametersRead: [available]);
var root = PlanNode.Then(PlanNode.Ok<Unit, int>(stockCount), PlanNode.Lambda(available, read));
var result = await PlanNode.RunAsync(root, default(Unit));
Console.WriteLine(result.IsOk && result.Value == stockCount);
```

## A reader node runs on its own

`PlanNode.RunAsync` starts with no variable bindings. Declaring the read in `parametersRead` does not make the variable available when you run the reader directly. The same happens when you run a node taken from a generated plan, such as the body of one of its lambdas.

```csharp
using Foam;

var available = PlanNode.Parameter<int>("available", new("StockWorkflow.cs", 12, 9));
var read = PlanNode.Ok<Unit, int>((ref _, scope) => scope.Get(available),
    parametersRead: [available]);
await PlanNode.RunAsync(read, default(Unit));
```

Run the enclosing node so its lambda binds the variable before the reader runs.

```csharp
using System;
using Foam;

const int stockCount = 12;
var available = PlanNode.Parameter<int>("available", new("StockWorkflow.cs", 12, 9));
var read = PlanNode.Ok<Unit, int>((ref _, scope) => scope.Get(available),
    parametersRead: [available]);
var root = PlanNode.Then(PlanNode.Ok<Unit, int>(stockCount), PlanNode.Lambda(available, read));
var result = await PlanNode.RunAsync(root, default(Unit));
Console.WriteLine(result.IsOk && result.Value == stockCount);
```

## An unbound read is missing from `parametersRead`

The handwritten `Ok` callback reads a variable that no lambda binds. Foam cannot inspect the callback, so `new Plan` accepts the node and the read fails at run time.

```csharp
using Foam;

var available = PlanNode.Parameter<int>("available", new("StockWorkflow.cs", 12, 9));
var read = PlanNode.Ok<Result<int>, int>((ref _, scope) => scope.Get(available));
var plan = new Plan<Result<int>, int>(read);
await StepRuntime.Default.RunAsync(plan, Flow.Ok(12), default);
```

List every variable read by the callback in `parametersRead` and bind those same instances in enclosing lambdas. Adding the missing declaration without the binding would report FOAM920 instead.

```csharp
using System;
using Foam;

var request = Flow.Ok(12);
var available = PlanNode.Parameter<int>("available", new("StockWorkflow.cs", 12, 9));
var read = PlanNode.Ok<Result<int>, int>((ref _, scope) => scope.Get(available),
    parametersRead: [available]);
var source = PlanNode.Ok<Result<int>, int>(static (ref step, _) => step.Value);
var root = PlanNode.Then(source, PlanNode.Lambda(available, read));
var plan = new Plan<Result<int>, int>(root);
var result = await StepRuntime.Default.RunAsync(plan, request, default);
Console.WriteLine(result.IsOk && result.Value == request.Value);
```

## A lazy callee reads a variable bound only in the caller

Foam does not resolve a lazy shared callee when it validates the caller's plan. The callee starts with an empty scope, even though the caller's lambda binds `available` and the callee declares the read.

```csharp
using Foam;

var available = PlanNode.Parameter<int>("available", new("StockWorkflow.cs", 12, 9));
var callee = PlanNode.Ok<Result<int>, int>((ref _, scope) => scope.Get(available),
    parametersRead: [available]);
var call = PlanNode.Call<Result<int>, Result<int>, int>(static (ref step, _) => step, () => callee);
var source = PlanNode.Ok<Result<int>, int>(static (ref step, _) => step.Value);
var root = PlanNode.Then(source, PlanNode.Lambda(available, call));
var plan = new Plan<Result<int>, int>(root);
await StepRuntime.Default.RunAsync(plan, Flow.Ok(12), default);
```

For a callee tied to this caller, pass the callee node itself instead of a plan factory. Foam validates its declared reads against the caller's bindings. Every concrete callee receives the caller's scope, whether or not it declares an unbound read of its own. Still list all reads in `parametersRead` so plan validation can catch missing bindings.

If the callee must stay lazy and shared, pass the value as a step argument instead of reading the caller's variable from the callee.

```csharp
using System;
using Foam;

var request = Flow.Ok(12);
var available = PlanNode.Parameter<int>("available", new("StockWorkflow.cs", 12, 9));
var callee = PlanNode.Ok<Result<int>, int>((ref _, scope) => scope.Get(available),
    parametersRead: [available]);
var call = PlanNode.Call<Result<int>, Result<int>, int>(static (ref step, _) => step, callee);
var source = PlanNode.Ok<Result<int>, int>(static (ref step, _) => step.Value);
var root = PlanNode.Then(source, PlanNode.Lambda(available, call));
var plan = new Plan<Result<int>, int>(root);
var result = await StepRuntime.Default.RunAsync(plan, request, default);
Console.WriteLine(result.IsOk && result.Value == request.Value);
```

# What not to do

Do not create another `ParameterNode` with the same name and type to restore a missing binding. It is a different variable. Keep the lambda and its readers on the same parameter instance when you rewrite the plan.

# Related

- [FOAM916: Replacement target not in plan](./foam916.md): plan replacement also uses node identity rather than matching by name or shape.
- [FOAM920: Plan has unbound variable reads](./foam920.md)
- [FOAM921: Direct variable replacement](./foam921.md): `Replace` rejects replacing a binding variable directly.
