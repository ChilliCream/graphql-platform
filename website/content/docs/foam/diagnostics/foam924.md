---
title: "FOAM924"
metaTitle: "FOAM924: Invalid OrElse result - Foam"
description: "Invalid OrElse result: what this Foam runtime error means and how to fix it."
---

**Invalid OrElse result.** This is a runtime error. Foam throws it while your code runs.

# What you saw

When the handler returns a plain error:

```text wrap
[FOAM924] OrElse returned an invalid value. The handler returned 'StockUnavailable'. Return a step of the source's result type, Error(newError), or the original error. See https://chillicream.com/docs/foam/diagnostics/foam924 or docs/diagnostics/foam924.md in the Foam package.
```

When the handler returns null:

```text wrap
[FOAM924] OrElse returned null. Return a step of the source's result type, Error(newError), or the original error. See https://chillicream.com/docs/foam/diagnostics/foam924 or docs/diagnostics/foam924.md in the Foam package.
```

# Why it fires

The `OrElse` handler receives the source's error object. It can return an `IStep<T>` with the same result type as the source (including `Ok(...)`), or an untyped `Failure` from `Error(...)`. Returning the same error object, either directly (`_ => error`) or as `Error(error)`, preserves the original declared type. Any other return, including `null` or a step with a different result type, throws `InvalidOperationException`.

Foam checks an inline handler at build time, in a `[Step]` composition and in a fluent chain. It rejects a replacement error returned directly from `OrElse` ([FOAM308](./foam308.md)). In a `[Step]` composition it also checks the whole-error parameter ([FOAM306](./foam306.md)). Use `MapError` to translate failures, and return an error rather than a step from it ([FOAM307](./foam307.md)). In a fluent chain outside a `[Step]`, a parameter that the handler assigns no longer counts as the received error, so returning it is also FOAM308.

The examples below pass the handler as a variable. Foam cannot check a handler that is not written inline, so it checks the returned value at run time and reports FOAM924.

# How to fix it

Run each example separately as `Program.cs`.

## An arm returns a plain error

The `MissingStock` arm returns an error object instead of a step.

```csharp
using System;
using Foam;
using static Foam.Flow;

IStep<int> stock = (Result<int>)Error(new MissingStock());
Func<object, object> handler = error => error switch
{
    MissingStock => new StockUnavailable(),
    _ => error
};
var step = stock.OrElse(handler);
await new StepExecutor().ExecuteAsync(step);

sealed record MissingStock;
sealed record StockUnavailable;
```

If you mean to replace the error, use `MapError` and return the new error object. The result is still a declared failure, and the example prints `StockUnavailable`.

```csharp
using System;
using Foam;
using static Foam.Flow;

IStep<int> stock = (Result<int>)Error(new MissingStock());
var step = stock.MapError(error => error switch
{
    MissingStock => new StockUnavailable(),
    _ => error
});
var result = await new StepExecutor().ExecuteAsync(step);
Console.WriteLine(result.Error.Type.Name);

sealed record MissingStock;
sealed record StockUnavailable;
```

## An arm returns null

A null arm does not keep the failure.

```csharp
using System;
using Foam;
using static Foam.Flow;

IStep<int> stock = (Result<int>)Error(new MissingStock());
Func<object, object> handler = error => error switch
{
    MissingStock => null!,
    _ => error
};
var step = stock.OrElse(handler);
await new StepExecutor().ExecuteAsync(step);

sealed record MissingStock;
```

Return a step. Here `Ok(0)` gives the stock count to use when stock data is missing. The example prints `0`. To keep the failure instead, return `error`.

```csharp
using System;
using Foam;
using static Foam.Flow;

IStep<int> stock = (Result<int>)Error(new MissingStock());
var step = stock.OrElse(error => error switch
{
    MissingStock => Ok(0),
    _ => error
});
var result = await new StepExecutor().ExecuteAsync(step);
Console.WriteLine(result.Value);

sealed record MissingStock;
```

`Error(new StockUnavailable())` is also a valid replacement.

# Related

- [FOAM925: Invalid MapError result](./foam925.md): return an error when mapping or a step when recovering.
- [Composition guide](../composition/index.md): how steps handle declared failures.
