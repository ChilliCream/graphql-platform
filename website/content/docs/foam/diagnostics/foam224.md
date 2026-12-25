---
title: "FOAM224"
metaTitle: "FOAM224: Step contract not used - Foam"
description: "Step contract not used: what this Foam build warning means and how to fix it."
---

**Step contract not used.** This is a build warning. Your build still succeeds.

# What you saw

```text wrap
'HandC' is composed in 'Owner' without its step contract. Foam reads a '[StepContract]' only from another assembly, so 'HandC' can fail with unknown errors here. Remove the attribute, or move 'HandC' to another project. See https://chillicream.com/docs/foam/diagnostics/foam224 or docs/diagnostics/foam224.md in the Foam package.
```

# Why it fires

Foam reports this warning on each constructor call that composes a handwritten `[StepContract]` step in its own assembly, not on the declaration. The call still runs, but Foam treats it like a handwritten step without a contract: its errors and services are unknown, and Foam does not use its declared conditions.

A `MapError` or `OrElse` switch over this source needs a catch-all arm ([FOAM310](./foam310.md)). A generated step that lets these failures escape publishes unknown errors to callers, including those in another assembly. A Mocha message must handle them before the message boundary ([FOAM601](./foam601.md)).

If ignoring the contract is intentional, suppress FOAM224 with a `#pragma warning disable FOAM224` around `Execute` (restore it afterwards) or a per-file `.editorconfig` entry (`dotnet_diagnostic.FOAM224.severity = none`). A pragma cannot single out one of two uses inside the same `Execute` expression: [FOAM217](./foam217.md) rejects directives inside a composition expression.

# How to fix it

The hand-written steps on this page use an API that is still [planned](../execution-plans.md).

## Remove the attribute if callers do not need the contract

This project composes `new HandC(M)` and reports `FOAM224`:

```csharp
using Foam;
using System.Threading.Tasks;

[StepContract(typeof(Missing))]
public sealed record HandC(int Value) : IStep<int>
{
    private static readonly Plan<HandC, int> s_plan = new(
        PlanNode.LeafAsync<HandC, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute() => new(Flow.Ok(Value));
}

public sealed record Missing;

[Step]
public sealed partial record Owner(int M)
{
    private IStep<int> Execute() => new HandC(M);
}
```

Remove `[StepContract]`. The composition still treats `HandC` as opaque, but there is no unused contract to report:

```csharp
using Foam;
using System.Threading.Tasks;

public sealed record HandC(int Value) : IStep<int>
{
    private static readonly Plan<HandC, int> s_plan = new(
        PlanNode.LeafAsync<HandC, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute() => new(Flow.Ok(Value));
}

[Step]
public sealed partial record Owner(int M)
{
    private IStep<int> Execute() => new HandC(M);
}
```

## Move the step to a referenced project if callers need the contract

With the following two files in the same project, `Owner` still reports `FOAM224` at `new HandC(M)`. Declaring a factory does not make the contract available to callers in that same project.

```csharp
// HandC.cs
using Foam;
using System.Threading.Tasks;

namespace Library;

[StepContract(typeof(Missing))]
public sealed record HandC(int Value) : IStep<int>
{
    private static readonly Plan<HandC, int> s_plan = new(
        PlanNode.LeafAsync<HandC, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute() => new(Flow.Ok(Value));
}

public sealed record Missing;

public static class Steps
{
    [StepFactory]
    public static HandC HandC(int value) => new(value);
}
```

```csharp
// Owner.cs
using Foam;
using Library;

[Step]
public sealed partial record Owner(int M)
{
    private IStep<int> Execute() => new HandC(M);
}
```

Move `HandC.cs` to the `Library` project unchanged. Reference `Library` from the project that contains `Owner.cs` and call the imported factory. Foam can now read the contract, including `Library.Missing`:

```csharp
// Owner.cs
using Foam;
using static Library.Steps;

[Step]
public sealed partial record Owner(int M)
{
    private IStep<int> Execute() => HandC(M);
}
```

# Related

- [Wrap steps](../wrapping-steps.md)
- [Composition](../composition/index.md)
