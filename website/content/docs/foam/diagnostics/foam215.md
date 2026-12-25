---
title: "FOAM215"
metaTitle: "FOAM215: Step object initializer - Foam"
description: "Step object initializer: what this Foam build error means and how to fix it."
---

**Step object initializer.** This is a build error.

# What you saw

```text wrap
'Orders.SaveOrder' initializes 'Orders.Save' outside its positional inputs. Found '{ Quantity = Replacement }' on 'new Save(Original) { Quantity = Replacement }'. Pass the values as positional inputs. Do not replace the initializer with a with-expression. See https://chillicream.com/docs/foam/diagnostics/foam215 or docs/diagnostics/foam215.md in the Foam package.
```

# Why it fires

In a composition, pass a `[Step]` record's inputs through its positional constructor or generated factory, without an object initializer. Foam checks the values supplied at the call and cannot guarantee that those checks still hold if the initializer replaces an input after construction. The generator rejects the initializer syntax even when the braces are empty.

# How to fix it

## An initializer overwrites a constructor argument

`Save` receives `Original` in its constructor, but the initializer replaces it with `Replacement`. The same rule applies when the construction is inside a continuation such as `Then`.

```csharp
using Foam;

namespace Orders;

[Step]
public sealed partial record Save(int Quantity)
{
    private Result<int> Execute() => Flow.Ok(Quantity);
}

[Step]
public sealed partial record SaveOrder(int Original, int Replacement)
{
    private IStep<int> Execute() => new Save(Original) { Quantity = Replacement };
}
```

Pass the value the step should use directly to its factory.

```csharp
using Foam;
using static Orders.Steps;

namespace Orders;

[Step]
public sealed partial record Save(int Quantity)
{
    private Result<int> Execute() => Flow.Ok(Quantity);
}

[Step]
public sealed partial record SaveOrder(int Original, int Replacement)
{
    private IStep<int> Execute() => Save(Replacement);
}
```

## An initializer supplies an input on a record struct

`new Save { ... }` uses the struct's parameterless constructor and sets `Quantity` afterward.

```csharp
using Foam;

namespace Orders;

[Step]
public readonly partial record struct Save(int Quantity)
{
    private Result<int> Execute() => Flow.Ok(Quantity);
}

[Step]
public sealed partial record SaveOrder(int Quantity)
{
    private IStep<int> Execute() => new Save { Quantity = Quantity };
}
```

Pass `Quantity` to the factory instead of setting it in braces.

```csharp
using Foam;
using static Orders.Steps;

namespace Orders;

[Step]
public readonly partial record struct Save(int Quantity)
{
    private Result<int> Execute() => Flow.Ok(Quantity);
}

[Step]
public sealed partial record SaveOrder(int Quantity)
{
    private IStep<int> Execute() => Save(Quantity);
}
```

## The initializer is empty

Even `{ }` counts as an initializer.

```csharp
using Foam;

namespace Orders;

[Step]
public sealed partial record Save(int Quantity)
{
    private Result<int> Execute() => Flow.Ok(Quantity);
}

[Step]
public sealed partial record SaveOrder(int Quantity)
{
    private IStep<int> Execute() => new Save(Quantity) { };
}
```

Pass the intended value to the factory without an initializer.

```csharp
using Foam;
using static Orders.Steps;

namespace Orders;

[Step]
public sealed partial record Save(int Quantity)
{
    private Result<int> Execute() => Flow.Ok(Quantity);
}

[Step]
public sealed partial record SaveOrder(int Quantity)
{
    private IStep<int> Execute() => Save(Quantity);
}
```

# What not to do

Do not use a `with` expression to set the input on a copy of the step. That still replaces the value outside the positional inputs, and Foam cannot compose that expression as a step call ([FOAM201](./foam201.md)).

# Related

- [FOAM216: Non-positional step constructor call](./foam216.md): the call selects a constructor other than the positional one.
- [FOAM201: Unrecognized plan construct](./foam201.md): the expression has no supported plan form, such as target-typed `new` in a composition.
- [FOAM104: Non-positional step input storage](./foam104.md): the declaration bypasses the record's own positional inputs.
- [Compose steps](../composition/index.md): pass values from one step to the next.
