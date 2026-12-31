---
title: "FOAM207"
metaTitle: "FOAM207: Direct execution inside composition - Foam"
description: "Direct execution inside composition: what this Foam build error means and how to fix it."
---

**Direct execution inside composition.** This is a build error.

# What you saw

```text wrap
'ReadQuantity' executes 'Stock.LoadQuantity(Requested).Execute()' directly. 'Stock.LoadQuantity.Execute()' runs work while Execute builds the plan. Replace the direct execution with a composed call. Move imperative work into a leaf. Do not wrap the execution call in Ok. See https://chillicream.com/docs/foam/diagnostics/foam207 or docs/diagnostics/foam207.md in the Foam package.
```

# Why it fires

A composition's `Execute` describes work for Foam to run; it must not run steps or dispatch messages directly. A direct call runs outside the plan, so Foam cannot guarantee that the work uses the plan's scope or that its failures follow the plan's error handling.

# How to fix it

## The composition reads a step's outcome directly

This composition calls `Execute` on a step to get its value, then adds one. The example leaves `Stock.LoadQuantity.Execute` public to show FOAM207; that declaration also reports [FOAM209](./foam209.md). Making it private without repairing the call gives C# error CS0122.

```csharp
using Foam;

public static partial class Stock
{
    [Step]
    public sealed partial record LoadQuantity(int Requested)
    {
        public Result<int> Execute() => Flow.Ok(Requested);
    }
}

[Step]
public sealed partial record ReadQuantity(int Requested)
{
    private IStep<int> Execute() => Flow.Ok(Stock.LoadQuantity(Requested).Execute().Value + 1);
}
```

Compose the step first. Use `Map` to add one after the step succeeds. If it fails, Foam skips the projection and passes the failure on. Use `Then` instead if the value is needed by another step.

```csharp
using Foam;

public static partial class Stock
{
    [Step]
    public sealed partial record LoadQuantity(int Requested)
    {
        private Result<int> Execute() => Flow.Ok(Requested);
    }
}

[Step]
public sealed partial record ReadQuantity(int Requested)
{
    private IStep<int> Execute() => Stock.LoadQuantity(Requested).Map(quantity => quantity + 1);
}
```

The same rule applies when you run a step with `RunAsync`, `StepContext.InvokeAsync`, `IStepExecutor.ExecuteAsync`, `StepRuntime.RunAsync`, or `StepRuntime.ExecuteAsync`. An inherited or overridden `IStep<T>.RunAsync` implementation still counts, and so does `ExecuteAsync` on `StepExecutor` or any other `IStepExecutor` implementation. Using `?.` does not change the rule.

## The composition runs a step with an executor

`ReadQuantity` blocks on `IStepExecutor.ExecuteAsync` to read the quantity. The call runs while Foam builds the plan.

```csharp
using Foam;

public static partial class Stock
{
    [Step]
    public sealed partial record LoadQuantity(int Requested)
    {
        private Result<int> Execute() => Flow.Ok(Requested);
    }
}

[Step]
public sealed partial record ReadQuantity(IStepExecutor Executor, int Requested)
{
    private IStep<int> Execute()
        => Flow.Ok(Executor.ExecuteAsync(Stock.LoadQuantity(Requested)).AsTask().GetAwaiter().GetResult().Value + 1);
}
```

Compose `Stock.LoadQuantity` and remove the executor from the step's inputs. Call `ExecuteAsync` outside the composition, on `ReadQuantity` itself.

```csharp
using System.Threading;
using System.Threading.Tasks;
using Foam;

public static partial class Stock
{
    [Step]
    public sealed partial record LoadQuantity(int Requested)
    {
        private Result<int> Execute() => Flow.Ok(Requested);
    }
}

[Step]
public sealed partial record ReadQuantity(int Requested)
{
    private IStep<int> Execute() => Stock.LoadQuantity(Requested).Map(quantity => quantity + 1);
}

public sealed class QuantityReader(IStepExecutor executor)
{
    public ValueTask<ReadQuantity.Result> ReadAsync(int requested, CancellationToken cancellationToken)
        => executor.ExecuteAsync(new ReadQuantity(requested), cancellationToken);
}
```

## The composition returns the result of running a step

If `Execute` returns `Stock.LoadQuantity(Requested).RunAsync(Context)`, return `Stock.LoadQuantity(Requested)` instead. The direct return can also report [FOAM201](./foam201.md): the invocation does not describe a plan node. When `Execute` directly returns a `RunAsync` call on a bound step factory, FOAM207 can suggest the factory call itself.

## The composition dispatches a Mocha message

The analyzer checks `ISender.SendAsync`, `ISender.QueryAsync`, and calls to a Mocha command or query handler's `HandleAsync`. In this example, `GetStock` belongs to another handler and is not a Foam step. These examples require `Mocha.Mediator`.

```csharp
using Foam;
using Mocha.Mediator;

public sealed record GetStock(string Sku) : IQuery<int>;

[Step]
public sealed partial record ReadStock(ISender Sender, string Sku)
{
    private IStep<int> Execute() => Flow.Ok(Sender.QueryAsync(new GetStock(Sku)).GetAwaiter().GetResult());
}
```

Move dispatch into an async leaf that takes `ISender` and `CancellationToken` as `Execute` parameters. Pass the token to Mocha and compose the leaf. If the message is already a Foam step and you do not need mediator dispatch, compose that step directly instead.

```csharp
using System.Threading;
using System.Threading.Tasks;
using Foam;
using Mocha.Mediator;

public sealed record GetStock(string Sku) : IQuery<int>;

public static partial class Stock
{
    [Step]
    public sealed partial record FetchStock(string Sku)
    {
        private async ValueTask<Result<int>> Execute(ISender sender, CancellationToken cancellationToken)
            => Flow.Ok(await sender.QueryAsync(new GetStock(Sku), cancellationToken));
    }
}

[Step]
public sealed partial record ReadStock(string Sku)
{
    private IStep<int> Execute() => Stock.FetchStock(Sku);
}
```

# What not to do

Do not wrap the direct call in `Ok`. C# still evaluates the argument before calling `Ok`, so the work still runs outside the plan. A helper returning `IStep<T>` does not make the work visible to Foam either. Use a declared leaf that returns an outcome instead.

# Related

- [FOAM201: Unrecognized plan construct](./foam201.md): an expression cannot become a plan node.
- [FOAM205: Step used as data](./foam205.md): a step is constructed but not composed.
- [FOAM212: Helper returning a step](./foam212.md): a helper hides the steps from the generator.
- [Composition](../composition/index.md): pass successful values to the next operation.
- [Dispatch a step through Mocha](../hosting.md#mocha): expose a Foam step through the mediator.
