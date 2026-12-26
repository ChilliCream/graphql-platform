---
title: "FOAM104"
metaTitle: "FOAM104: Non-positional step input storage - Foam"
description: "Non-positional step input storage: what this Foam build error means and how to fix it."
---

**Non-positional step input storage.** This is a build error.

# What you saw

```text wrap
'Job' does not use its positional inputs directly. 'Id' bypasses the input list '(int Id)'. Use only the record's own positional inputs: 'partial record Job(int Id)'. Move custom construction logic into Execute. Do not redeclare a positional property. See https://chillicream.com/docs/foam/diagnostics/foam104 or docs/diagnostics/foam104.md in the Foam package.
```

For an extra constructor, the message names its signature instead of the input, for example: `'Measure.Measure(string)' bypasses the input list '(int Length)'.`

# Why it fires

A step must use its record's positional constructor and the properties C# synthesizes for that record's own positional inputs. With another instance constructor or different input storage, Foam cannot guarantee that the values a call passes are the values `Execute` reads.

# How to fix it

## The record declares another instance constructor

```csharp
using Foam;

[Step]
public sealed partial record Measure(int Length)
{
    public Measure(string text) : this(text.Length) { }

    private Result<int> Execute() => Flow.Ok(Length);
}
```

Remove the extra constructor. If the conversion belongs to the caller, compute the value there and pass it to the positional input.

```csharp
using Foam;
using static Steps;

[Step]
public sealed partial record Measure(int Length)
{
    private Result<int> Execute() => Flow.Ok(Length);
}

[Step]
public sealed partial record MeasureText(string Text)
{
    private IStep<int> Execute() => Measure(Text.Length);
}
```

## The record redeclares a positional member

An explicit property replaces the property C# would synthesize for `Id`. A field or a computed property named `Id` does the same.

```csharp
using System;
using Foam;

[Step]
public sealed partial record Job(int Id)
{
    public int Id { get; } = Math.Max(0, Id);

    private Result<int> Execute() => Flow.Ok(Id);
}
```

Remove the member. Apply the normalization in `Execute`, leaving the stored input intact.

```csharp
using System;
using Foam;

[Step]
public sealed partial record Job(int Id)
{
    private Result<int> Execute() => Flow.Ok(Math.Max(0, Id));
}
```

## The record inherits a positional property

`Read` uses the `Item` property from `Input` instead of getting its own.

```csharp
using Foam;

public record Input(int Item);

[Step]
public sealed partial record Read(int Item) : Input(Item)
{
    private Result<int> Execute() => Flow.Ok(Item);
}
```

Keep `Item` on the step's parameter list and remove the inheritance that supplies its storage.

```csharp
using Foam;

[Step]
public sealed partial record Read(int Item)
{
    private Result<int> Execute() => Flow.Ok(Item);
}
```

# What not to do

Do not redeclare a positional property even if it just copies the value, as in `public int Id { get; } = Id;`. An initializer that guards a value with `?? throw` still replaces the synthesized property. Validate in `Execute` instead and return a failure if the input is invalid. Making an extra constructor private or changing its overload priority does not make it positional.

# Related

- [Your first Foam step](../first-step.md): declare a step with its own positional inputs.
- [FOAM101, FOAM107, and FOAM108](./index.md#declarations): invalid step records, reserved members, and reserved step type names.
- [FOAM215 and FOAM216](./index.md#composition): object initializers and non-positional constructors at composition call sites.
- [FOAM505, FOAM506, and FOAM507](./index.md#scopes-and-resources): wrapper signature and child execution errors.
- [FOAM602 and FOAM603](./index.md#mocha): message interface and entry precondition errors.
