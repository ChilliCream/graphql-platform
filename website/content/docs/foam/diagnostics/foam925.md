---
title: "FOAM925"
metaTitle: "FOAM925: Invalid MapError result - Foam"
description: "Invalid MapError result: what this Foam runtime error means and how to fix it."
---

**Invalid MapError result.** This is a runtime error. Foam throws it while your code runs.

# What you saw

When the selector returns a step:

```text wrap
[FOAM925] MapError returned a step. The selector returned 'Foam.Result<int>'. Return the new error, or use OrElse to run a step. See https://chillicream.com/docs/foam/diagnostics/foam925 or docs/diagnostics/foam925.md in the Foam package.
```

When the selector returns null:

```text wrap
[FOAM925] MapError returned null. Return a non-null error or Error(newError). See https://chillicream.com/docs/foam/diagnostics/foam925 or docs/diagnostics/foam925.md in the Foam package.
```

# Why it fires

The `MapError` selector receives the source's error object. It can return a new non-null error object or an untyped `Failure` from `Error(...)`. Returning the same error object, either directly (`_ => error`) or as `Error(error)`, keeps the original declared type. Returning a step of any result type or `null` throws `InvalidOperationException`.

Foam checks an inline selector at build time, in a `[Step]` composition and in a fluent chain. It rejects a recognizable step returned from `MapError` ([FOAM307](./foam307.md)). In a `[Step]` composition it also checks direct uses of the whole error ([FOAM306](./foam306.md)). To run a step instead, use `OrElse`, whose arms cannot return a replacement error directly ([FOAM308](./foam308.md)).

The examples below pass the selector as a variable. Foam cannot check a selector that is not written inline, so Foam checks the returned value at run time and reports FOAM925.

# How to fix it

Run each example separately as `Program.cs`.

## An arm returns a step

The selector tries to recover with `Ok(0)`, which is a step, not an error.

```csharp
using System;
using Foam;
using static Foam.Flow;

IStep<int> stock = (Result<int>)Error(new MissingStock());
Func<object, object> selector = error => error switch
{
    MissingStock => Ok(0),
    _ => error
};
var step = stock.MapError(selector);
await new StepExecutor().ExecuteAsync(step);

sealed record MissingStock;
```

Switch to `OrElse` when you want to run a fallback step. This prints `0`.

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

## An arm returns null

A null arm does not preserve or discard the original failure. There must be an error payload in the result.

```csharp
using System;
using Foam;
using static Foam.Flow;

IStep<int> stock = (Result<int>)Error(new MissingStock());
Func<object, object> selector = error => error switch
{
    MissingStock => null!,
    _ => error
};
var step = stock.MapError(selector);
await new StepExecutor().ExecuteAsync(step);

sealed record MissingStock;
```

Return a non-null error or return `error` unchanged. This selector maps `StockDenied` but passes `MissingStock` through. The example prints `MissingStock`.

```csharp
using System;
using Foam;
using static Foam.Flow;

IStep<int> stock = (Result<int>)Error(new MissingStock());
var step = stock.MapError(error => error switch
{
    StockDenied => new StockUnavailable(),
    _ => error
});
var result = await new StepExecutor().ExecuteAsync(step);
Console.WriteLine(result.Error.Type.Name);

sealed record MissingStock;
sealed record StockDenied;
sealed record StockUnavailable;
```

# Related

- [FOAM924: Invalid OrElse result](./foam924.md): an `OrElse` handler may return a matching step, a failure, or the original error.
- [Composition guide](../composition/index.md): how steps handle declared failures.
