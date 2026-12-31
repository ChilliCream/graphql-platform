---
title: "FOAM404"
metaTitle: "FOAM404: Unnamed postcondition argument - Foam"
description: "Unnamed postcondition argument: what this Foam build error means and how to fix it."
---

**Unnamed postcondition argument.** This is a build error.

# What you saw

```text wrap
'Quantities.CheckQuantity(Requested + Reserved)' establishes 'Positive' on input 'Quantity', but there is no named value. Found 'Requested + Reserved' for 'Quantity'. Bind the value before the call. Pass the same name to 'Orders.Quantities.CheckQuantity'. See https://chillicream.com/docs/foam/diagnostics/foam404 or docs/diagnostics/foam404.md in the Foam package.
```

# Why it fires

A check establishes a condition for the exact value it receives. With `[Proves<T>(When = true)]`, the step must also answer `true`. Foam needs a name at the call site to track the checked value. An inline calculation or an omitted argument gives it no name to track.

# How to fix it

The examples use `Quantities.CheckQuantity`. Its `[Ensures<Positive>]` guarantee applies to `Quantity` when the composition succeeds. Foam checks that `Quantities.CheckQuantity` tests `IsPositive` and trusts a `true` answer because of `[Proves<Positive>]`:

```csharp
using Foam;
using static Foam.Flow;

namespace Orders;

public sealed class Positive;
public sealed record InvalidQuantity(int Quantity);

public static partial class Quantities
{
    [Step]
    public sealed partial record CheckQuantity([Ensures<Positive>] int Quantity = 1)
    {
        private static bool IsPositive([Proves<Positive>] int quantity) => quantity > 0;

        private IStep<Unit> Execute() => IsPositive(Quantity) ? Ok() : Error(new InvalidQuantity(Quantity));
    }
}
```

## The call computes the argument inline

The check receives the sum, not either of the two inputs on its own.

```csharp
using Foam;

namespace Orders;

[Step]
public sealed partial record ValidateOrder(int Requested, int Reserved)
{
    private IStep<Unit> Execute() => Quantities.CheckQuantity(Requested + Reserved);
}
```

Compute the sum once. Use the `Then` parameter to name it and pass that same value to the check.

```csharp
using Foam;
using static Foam.Flow;

namespace Orders;

[Step]
public sealed partial record ValidateOrder(int Requested, int Reserved)
{
    private IStep<Unit> Execute() => Ok(Requested + Reserved).Then(quantity => Quantities.CheckQuantity(quantity));
}
```

## The call omits an optional argument

C# supplies `1`, but the composition has no name for that value.

```csharp
using Foam;

namespace Orders;

[Step]
public sealed partial record ValidateDefaultOrder
{
    private IStep<Unit> Execute() => Quantities.CheckQuantity();
}
```

Bind the declared default in the continuation and pass it explicitly.

```csharp
using Foam;
using static Foam.Flow;

namespace Orders;

[Step]
public sealed partial record ValidateDefaultOrder
{
    private IStep<Unit> Execute() => Ok(1).Then(quantity => Quantities.CheckQuantity(quantity));
}
```

# What not to do

Do not add an argument label such as `quantity:` to the inline calculation. That names the factory parameter, not the value. Passing the literal `1` directly also leaves the value unnamed.

# Related

- [FOAM401: Missing input condition](./foam401.md): a later call requires a fact that has not been established on the supplied value.
- [FOAM105: Non-value step input](./foam105.md) and [FOAM106: Factory parameter name collision](./foam106.md): the problem is in the input declaration.
- [FOAM204: Unmatched step argument](./foam204.md): no input matches the argument supplied at the call.
- [FOAM508: Omitted wrapper child](./foam508.md): the call omits the step that the wrapper runs.
- [Compare two values](../conditions/index.md#compare-two-values): give the check a named record that holds both values.
