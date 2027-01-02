---
title: "FOAM217"
metaTitle: "FOAM217: Directive inside composition - Foam"
description: "Directive inside composition: what this Foam build error means and how to fix it."
---

**Directive inside composition.** This is a build error.

# What you saw

```text wrap
'DisplayTemperature.Execute' contains a directive inside the composition. Found '#if FAHRENHEIT'. Place the directive around the complete Execute declaration, not inside it. See https://chillicream.com/docs/foam/diagnostics/foam217 or docs/diagnostics/foam217.md in the Foam package.
```

# Why it fires

Foam needs a directive-free `Execute` declaration that returns one composition expression. With a directive inside the method, the generator cannot reliably lift that expression into a static plan. An incomplete method can currently show this code alongside a C# syntax error; fix the C# error first.

# How to fix it

## A conditional directive splits the expression

Here `#if` selects part of the `Map` expression.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record DisplayTemperature(decimal Celsius)
{
    private IStep<decimal> Execute() => Ok(Celsius).Map(value =>
#if FAHRENHEIT
        value * 1.8m + 32m
#else
        value
#endif
    );
}
```

Put the conditional around the complete `Execute` declarations. Each build then has one complete method.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record DisplayTemperature(decimal Celsius)
{
#if FAHRENHEIT
    private IStep<decimal> Execute() => Ok(Celsius).Map(value => value * 1.8m + 32m);
#else
    private IStep<decimal> Execute() => Ok(Celsius).Map(value => value);
#endif
}
```

## A region sits inside the method

Even a directive that does not change the result, such as `#region`, must stay out of the composition.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record DoubleQuantity(int Quantity)
{
    private IStep<int> Execute()
    {
        #region Scaling
        return Ok(Quantity).Map(value => value * 2);
        #endregion
    }
}
```

Move the region around the whole declaration, or remove it if it is not needed.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record DoubleQuantity(int Quantity)
{
    #region Scaling
    private IStep<int> Execute()
    {
        return Ok(Quantity).Map(value => value * 2);
    }
    #endregion
}
```

# Related

- [FOAM102: Invalid Execute member](./foam102.md): the step needs one supported `Execute` declaration.
- [FOAM201: Unrecognized plan construct](./foam201.md) and [FOAM211: Statements before composition return](./foam211.md): other reasons an `Execute` body cannot become a plan.
