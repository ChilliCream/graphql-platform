---
title: "FOAM208"
metaTitle: "FOAM208: Discarded success value - Foam"
description: "Discarded success value: what this Foam build warning means and how to fix it."
---

**Discarded success value.** This is a build warning. Your build still succeeds.

# What you saw

```text wrap
'Items.ReadQuantity(Quantity).Do(quantity => Items.AddReserved(quantity, Reserved))' discards a success value in 'Inventory.ReadTotal'. 'quantity => Items.AddReserved(quantity, Reserved)' returns 'int'. Pass that value to the rest of the composition: 'Items.ReadQuantity(Quantity).Then(quantity => Items.AddReserved(quantity, Reserved))'. See https://chillicream.com/docs/foam/diagnostics/foam208 or docs/diagnostics/foam208.md in the Foam package.
```

# Why it fires

`Do` runs the next step after the first succeeds, but passes on the first step's value. Foam warns if the next step produces a value other than `Unit`, because the rest of the composition will not receive that value. A failure from either step still stops the sequence.

# How to fix it

Use these declarations with each composition below:

```csharp
using Foam;
using static Foam.Flow;

namespace Inventory;

public static partial class Items
{
    [Step]
    public sealed partial record ReadQuantity(int Quantity)
    {
        private Result<int> Execute() => Ok(Quantity);
    }
}

public static partial class Items
{
    [Step]
    public sealed partial record AddReserved(int Quantity, int Reserved)
    {
        private Result<int> Execute() => Ok(Quantity + Reserved);
    }
}
```

## `Do` keeps the original value

This composition calculates a total but returns the original quantity:

```csharp
using Foam;

namespace Inventory;

[Step]
public sealed partial record ReadTotal(int Quantity, int Reserved)
{
    private IStep<int> Execute() => Items.ReadQuantity(Quantity).Do(quantity => Items.AddReserved(quantity, Reserved));
}
```

Use `Then` to pass on the total instead:

```csharp
using Foam;

namespace Inventory;

[Step]
public sealed partial record ReadTotal(int Quantity, int Reserved)
{
    private IStep<int> Execute() => Items.ReadQuantity(Quantity).Then(quantity => Items.AddReserved(quantity, Reserved));
}
```

## The next step can be prebuilt

The same rule applies when the next step takes no input from the first. This composition returns `Original` instead of `Recounted`:

```csharp
using Foam;

namespace Inventory;

[Step]
public sealed partial record Recount(int Original, int Recounted)
{
    private IStep<int> Execute() => Items.ReadQuantity(Original).Do(Items.ReadQuantity(Recounted));
}
```

Use `Then` to return `Recounted`:

```csharp
using Foam;

namespace Inventory;

[Step]
public sealed partial record Recount(int Original, int Recounted)
{
    private IStep<int> Execute() => Items.ReadQuantity(Original).Then(Items.ReadQuantity(Recounted));
}
```

Foam omits the suggested replacement if keeping the next value would change the expression's result type, including nullability. For example, if the next step returns a `string` instead of an `int`, use `Then` and update the composition's return type if it should return that string. If the next step only performs an effect, such as logging, and has no useful result for any caller, make it return `Result<Unit>` with `Ok()` on success and keep `Do`.

# What not to do

Do not suppress the warning or convert a needed result to `Unit` just to silence it. Neither passes the value to the next step or returns it to the caller.

# Related

- [FOAM205: Step used as data](./foam205.md): a step is treated as data instead of being run.
- [Composition](../composition/then-do-map.md#do): choose whether to keep the first or the next value.
