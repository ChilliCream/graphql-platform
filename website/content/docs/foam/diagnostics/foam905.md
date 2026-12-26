---
title: "FOAM905"
metaTitle: "FOAM905: Missing scoped resource - Foam"
description: "Missing scoped resource: what this Foam runtime error means and how to fix it."
---

**Missing scoped resource.** This is a runtime error. Foam throws it while your code runs.

# What you saw

The first example throws an `InvalidOperationException` with this message:

```text wrap
[FOAM905] Step 'ReadLimit' at 'Program.cs(8,25)': Cannot resolve scoped resource 'int'. No enclosing scope provides that type. Enclose the call in 'Provide' with a resource of type 'int'. Do not provide the resource only to a sibling branch. See https://chillicream.com/docs/foam/diagnostics/foam905 or docs/diagnostics/foam905.md in the Foam package.
```

# Why it fires

A required `[Scoped]` parameter or a handwritten `StepContext.GetScoped<T>()` call needs an enclosing scope that provides the requested type. Foam matches the type registered in the scope, not the runtime type of the value, and throws if no enclosing scope matches.

# How to fix it

Run each example separately as `Program.cs` in a console project that references Foam and its generator. The hand-written steps on this page use an API that is still [planned](../execution-plans.md).

## A generated step runs without a required scope

Running `ReadLimit` directly leaves its required `[Scoped]` parameter without a provider. The message identifies the step and the location of its `Execute` declaration, not where it was invoked.

```csharp
using Foam;
using static Steps;

await new StepExecutor().ExecuteAsync(ReadLimit());
[Step]
public sealed partial record ReadLimit
{
    private Result<int> Execute([Scoped] int limit) => Flow.Ok(limit);
}
```

Wrap the step in `Flow.Provide` so the resource is in scope while `ReadLimit` runs:

```csharp
using System;
using Foam;
using static Steps;

var result = await new StepExecutor().ExecuteAsync(Flow.Provide(ReadLimit(), 42));
Console.WriteLine(result.IsOk ? "Read succeeded." : "Read failed.");

[Step]
public sealed partial record ReadLimit
{
    private Result<int> Execute([Scoped] int limit) => Flow.Ok(limit);
}
```

## A handwritten lookup finds no matching resource type

`GetScoped<int>()` throws the same code without step or location metadata. Here the value is an `int`, but `Provide` registers it as `object`.

```csharp
using System.Threading.Tasks;
using Foam;

await new StepExecutor().ExecuteAsync(Flow.Provide<int, object>(new ReadLimit(), 42));

public sealed record ReadLimit : IStep<int>
{
    private static readonly Plan<ReadLimit, int> s_plan = new(
        PlanNode.LeafAsync<ReadLimit, int>(
            static (ref step, context) => step.Execute(context),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute(StepContext context)
        => ValueTask.FromResult(Flow.Ok(context.GetScoped<int>()));
}
```

Pass the resource as `int` so the enclosing scope matches the lookup:

```csharp
using System;
using System.Threading.Tasks;
using Foam;

var result = await new StepExecutor().ExecuteAsync(Flow.Provide(new ReadLimit(), 42));
Console.WriteLine(result.IsOk ? "Read succeeded." : "Read failed.");

public sealed record ReadLimit : IStep<int>
{
    private static readonly Plan<ReadLimit, int> s_plan = new(
        PlanNode.LeafAsync<ReadLimit, int>(
            static (ref step, context) => step.Execute(context),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute(StepContext context)
        => ValueTask.FromResult(Flow.Ok(context.GetScoped<int>()));
}
```

# What not to do

Do not provide the resource only to a sibling branch. `Provide` makes the resource available only while its child runs, not to the other branches or to steps that run afterward.

# Related

- [FOAM502: Missing scoped resource](./foam502.md): the build-time diagnostic when Foam cannot prove a required resource is available at a checked entry point.
- [FOAM907: Null scoped resource](./foam907.md): the runtime diagnostic for trying to provide a null resource.
- [Manage resources](../resources/index.md#using): use `Provide` to make a resource available to a child step.
