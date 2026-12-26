---
title: "FOAM105"
metaTitle: "FOAM105: Non-value step input - Foam"
description: "Non-value step input: what this Foam build error means and how to fix it."
---

**Non-value step input.** This is a build error.

# What you saw

```text wrap
Input 'Id' of 'Job' must be passed by value. Found 'in int Id'. Declare it as 'int Id'. See https://chillicream.com/docs/foam/diagnostics/foam105 or docs/diagnostics/foam105.md in the Foam package.
```

# Why it fires

A `[Step]` record takes its positional inputs by value, without `params`. The generated factory and plan pass each input as written; they do not preserve references to caller variables or pack separate arguments into a collection.

# How to fix it

## An input is passed by reference

This declaration uses `in` to pass `Id` by reference. The same rule applies to `ref readonly`, `ref`, and `out`. C# also rejects `ref` and `out` on record positional parameters.

```csharp
using Foam;

namespace App;

[Step]
public readonly partial record struct Job(in int Id)
{
    private Result<int> Execute() => Flow.Ok(Id);
}
```

Remove the modifier and keep the input's type. If the caller needs an updated value, return it as the step's result instead of writing to the caller's variable.

```csharp
using Foam;

namespace App;

[Step]
public readonly partial record struct Job(int Id)
{
    private Result<int> Execute() => Flow.Ok(Id);
}
```

## An input uses `params`

This declaration uses `params` to accept separate arguments in place of an array.

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record CountIds(params int[] Ids)
{
    private Result<int> Execute() => Flow.Ok(Ids.Length);
}
```

Remove `params` but keep the array or collection type. At the call site, pass one collection instead of separate arguments.

```csharp
using Foam;
using static App.Steps;

namespace App;

[Step]
public sealed partial record CountIds(int[] Ids)
{
    private Result<int> Execute() => Flow.Ok(Ids.Length);
}

[Step]
public sealed partial record CountSampleIds
{
    private IStep<int> Execute() => CountIds(new[] { 1, 2, 3 });
}
```

# Related

- [FOAM104: Non-positional step input storage](./foam104.md): a constructor or member bypasses the positional input.
- [FOAM106: Factory parameter name collision](./foam106.md): two inputs generate the same factory parameter name.
- [FOAM204: Unmatched step argument](./foam204.md): a call supplies an argument with no matching input.
- [FOAM404: Unnamed postcondition argument](./foam404.md): a call supplies no named value for an input with `Proves` or `Ensures`.
- [FOAM508: Omitted wrapper child](./foam508.md): a call omits the child step that its wrapper runs.
- [Your first Foam step](../first-step.md): declare a step and pass its positional inputs.
