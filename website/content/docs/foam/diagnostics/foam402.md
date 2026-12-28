---
title: "FOAM402"
metaTitle: "FOAM402: Unproven postcondition - Foam"
description: "Unproven postcondition: what this Foam build error means and how to fix it."
---

**Unproven postcondition.** This is a build error.

# What you saw

```text wrap
'GetPositiveQuantity' does not establish 'Positive' on 'the result'. The successful path 'Ok(Quantity) at line 10' lacks that fact. Establish 'Positive' on 'the result' before returning success on that path. Do not add another Ensures annotation to stand in for a check. See https://chillicream.com/docs/foam/diagnostics/foam402 or docs/diagnostics/foam402.md in the Foam package.
```

# Why it fires

`[Ensures<T>]` promises a condition on the original input. `[return: Ensures<T>]` promises it on the returned value. Foam reports FOAM402 if any successful path through the composition leaves that condition unproven.

# How to fix it

The examples use `CheckQuantity`, a composition that guarantees `Positive` on success. Foam trusts a `true` answer from `IsPositive` because of `Proves` and verifies that `CheckQuantity` returns an error for `false`.

```csharp
using Foam;
using static Foam.Flow;

namespace Orders;

public sealed class Positive;
public sealed record InvalidQuantity(int Quantity);

[Step]
public sealed partial record CheckQuantity([Ensures<Positive>] int Quantity)
{
    private static bool IsPositive([Proves<Positive>] int quantity) => quantity > 0;

    private IStep<Unit> Execute() => IsPositive(Quantity) ? Ok() : Error(new InvalidQuantity(Quantity));
}
```

## The original input is not checked

`ValidateQuantity` guarantees that its input is positive, but `Ok()` succeeds without checking it.

```csharp
using Foam;
using static Foam.Flow;

namespace Orders;

[Step]
public sealed partial record ValidateQuantity([Ensures<Positive>] int Quantity)
{
    private IStep<Unit> Execute() => Ok();
}
```

Call the check on `Quantity` itself. If it fails, the composition fails too, so every successful path establishes `Positive`.

```csharp
using Foam;
using static Orders.Steps;

namespace Orders;

[Step]
public sealed partial record ValidateQuantity([Ensures<Positive>] int Quantity)
{
    private IStep<Unit> Execute() => CheckQuantity(Quantity);
}
```

The same rule applies in a wrapper: running its child does not by itself establish a fact on a separate wrapper input.

## The answer of the check is not tested

`IsPositive` returns a `bool`, and `When = true` says that the quantity is positive only when the answer is `true`. `RequirePositive` runs it, but succeeds for both answers.

```csharp
using Foam;
using static Foam.Flow;
using static Orders.Steps;

namespace Orders;

[Step]
public readonly partial record struct IsPositive([Proves<Positive>(When = true)] int Quantity)
{
    private bool Execute() => Quantity > 0;
}

[Step]
public sealed partial record RequirePositive([Ensures<Positive>] int Quantity)
{
    private IStep<Unit> Execute() => IsPositive(Quantity).Then(_ => Ok());
}
```

The message names the call and the answer: `'IsPositive(Quantity)' proves 'Positive' only when its answer is 'true'. Test the answer in a conditional, alone or as an operand of '&&'.` Return an error for the other answer.

```csharp
using Foam;
using static Foam.Flow;
using static Orders.Steps;

namespace Orders;

[Step]
public readonly partial record struct IsPositive([Proves<Positive>(When = true)] int Quantity)
{
    private bool Execute() => Quantity > 0;
}

[Step]
public sealed partial record RequirePositive([Ensures<Positive>] int Quantity)
{
    private IStep<Unit> Execute()
        => IsPositive(Quantity)
            .Then(positive => positive ? Ok() : Error(new InvalidQuantity(Quantity)));
}
```

`positive ? ... : ...` and `!positive ? ... : ...` count as a test. So does `positive && ... ? ... : ...`, where the true branch can rely on `Positive`. [FOAM401](./foam401.md#the-answer-of-the-check-is-not-tested) lists what does not count.

## The returned value is not checked

`Ok(Quantity)` says the step succeeded. It does not say the result is positive.

```csharp
using Foam;
using static Foam.Flow;

namespace Orders;

[Step]
public sealed partial record GetPositiveQuantity(int Quantity)
{
    [return: Ensures<Positive>]
    private IStep<int> Execute() => Ok(Quantity);
}
```

Use `Do` to check the value and keep it as the result.

```csharp
using Foam;
using static Foam.Flow;
using static Orders.Steps;

namespace Orders;

[Step]
public sealed partial record GetPositiveQuantity(int Quantity)
{
    [return: Ensures<Positive>]
    private IStep<int> Execute() => Ok(Quantity).Do(quantity => CheckQuantity(quantity));
}
```

## The check ran on a different value

Checking `Quantity` before `Map` does not establish that the quantity left after subtracting `Reserved` is positive.

```csharp
using Foam;
using static Foam.Flow;
using static Orders.Steps;

namespace Orders;

[Step]
public sealed partial record GetAvailableQuantity(int Quantity, int Reserved)
{
    [return: Ensures<Positive>]
    private IStep<int> Execute()
        => Ok(Quantity).Do(quantity => CheckQuantity(quantity)).Map(quantity => quantity - Reserved);
}
```

If only the available quantity must be positive, move the check after `Map`. That way, the composition guarantees `Positive` for the quantity it returns.

```csharp
using Foam;
using static Foam.Flow;
using static Orders.Steps;

namespace Orders;

[Step]
public sealed partial record GetAvailableQuantity(int Quantity, int Reserved)
{
    [return: Ensures<Positive>]
    private IStep<int> Execute()
        => Ok(Quantity).Map(quantity => quantity - Reserved).Do(available => CheckQuantity(available));
}
```

## A branch skips the check

The unavailable branch returns success without establishing `Positive` on `Quantity`.

```csharp
using Foam;
using static Foam.Flow;
using static Orders.Steps;

namespace Orders;

[Step]
public sealed partial record ValidateAvailableQuantity([Ensures<Positive>] int Quantity, bool InventoryAvailable)
{
    private IStep<Unit> Execute() => InventoryAvailable ? (IStep<Unit>)CheckQuantity(Quantity) : Ok();
}
```

Reject unavailable inventory before checking the quantity. If the rejecting step runs, its failure stops the sequence before the check.

```csharp
using Foam;
using static Foam.Flow;
using static Orders.Steps;

namespace Orders;

public sealed record InventoryUnavailable;

[Step]
public sealed partial record RejectUnavailableInventory
{
    private Result<Unit> Execute() => Error(new InventoryUnavailable());
}

[Step]
public sealed partial record ValidateAvailableQuantity([Ensures<Positive>] int Quantity, bool InventoryAvailable)
{
    private IStep<Unit> Execute()
        => (InventoryAvailable ? (IStep<Unit>)Ok() : RejectUnavailableInventory()).Then(_ => CheckQuantity(Quantity));
}
```

## Recovery returns an unchecked value

The check can fail, and `OrElse` can turn its failure into a success with an unchecked result.

```csharp
using Foam;
using static Foam.Flow;
using static Orders.Steps;

namespace Orders;

[Step]
public sealed partial record GetQuantityOrFallback(int Quantity, int Fallback)
{
    [return: Ensures<Positive>]
    private IStep<int> Execute()
        => Ok(Quantity)
            .Do(quantity => CheckQuantity(quantity))
            .OrElse(error =>
                error switch
                {
                    InvalidQuantity => Ok(Fallback),
                    _ => error
                }
            );
}
```

Check the fallback before returning it. A successful fallback can establish a fact about the result, but not about the original input.

```csharp
using Foam;
using static Foam.Flow;
using static Orders.Steps;

namespace Orders;

[Step]
public sealed partial record GetQuantityOrFallback(int Quantity, int Fallback)
{
    [return: Ensures<Positive>]
    private IStep<int> Execute()
        => Ok(Quantity)
            .Do(quantity => CheckQuantity(quantity))
            .OrElse(error =>
                error switch
                {
                    InvalidQuantity => Ok(Fallback).Do(fallback => CheckQuantity(fallback)),
                    _ => error
                }
            );
}
```

# What not to do

Do not replace the check with a method that declares `[Proves<Positive>]` and always returns `true`. Foam trusts the answer, so callers could use a negative quantity as if it were positive.

# Related

- [FOAM401: Missing input condition](./foam401.md): a call requires a fact that is missing on the supplied value.
- [FOAM403: Condition without an establishing step](./foam403.md): no visible step can establish the required fact.
- [FOAM404: Unnamed postcondition argument](./foam404.md): Foam has no named input value to attach a fact to.
- [Guarantee a condition from an operation](../conditions/index.md#guarantee-a-condition-from-an-operation).
