---
title: "FOAM108"
metaTitle: "FOAM108: Reserved step type name - Foam"
description: "Reserved step type name: what this Foam build error means and how to fix it."
---

**Reserved step type name.** This is a build error.

# What you saw

```text wrap
Step type 'Steps' uses a reserved name. Foam reserves 'Steps' for the generated factory or extension type. Rename the record to a non-reserved name and update its uses. See https://chillicream.com/docs/foam/diagnostics/foam108 or docs/diagnostics/foam108.md in the Foam package.
```

# Why it fires

Foam reserves `Steps` for generated factories and `StepExtensions` for generated extension methods. A step type cannot use either name because Foam needs those names free for the generated types in the step's namespace.

# How to fix it

Rename the step type and update references to it, including any factory calls that use the old name. If the declaration also has an invalid shape, renaming can reveal [FOAM101](./foam101.md).

## The step is named `Steps`

```csharp
using Foam;

namespace Orders;

[Step]
public sealed partial record Steps(int Quantity)
{
    private Result<int> Execute() => Flow.Ok(Quantity);
}
```

Rename the record to `CountItems`. Import `Orders.Steps` with `using static` and call `CountItems(3)`.

```csharp
using Foam;
using static Orders.Steps;

namespace Orders;

[Step]
public sealed partial record CountItems(int Quantity)
{
    private Result<int> Execute() => Flow.Ok(Quantity);
}

public static class SampleOrder
{
    public static IStep<int> Count() => CountItems(3);
}
```

## The step is named `StepExtensions`

```csharp
using Foam;

namespace Orders;

[Step]
public sealed partial record StepExtensions(int Quantity)
{
    private Result<int> Execute() => Flow.Ok(Quantity + 1);
}
```

Rename the record to `AddItem`. Import `Orders.Steps` with `using static` and call `AddItem(3)`.

```csharp
using Foam;
using static Orders.Steps;

namespace Orders;

[Step]
public sealed partial record AddItem(int Quantity)
{
    private Result<int> Execute() => Flow.Ok(Quantity + 1);
}

public static class SampleOrder
{
    public static IStep<int> CountAfterAddingOne() => AddItem(3);
}
```

# Related

- [FOAM101: Invalid step record declaration](./foam101.md): the declaration has an unsupported shape.
- [FOAM107: Reserved step member name](./foam107.md): a member name is reserved, not the record name.
- [FOAM104: Non-positional step input storage](./foam104.md): an input bypasses the record's positional storage.
- [FOAM602: Multiple message interfaces](./foam602.md) and [FOAM603: Message entry precondition](./foam603.md): declaration errors for Mocha steps.
- [Your first Foam step](../first-step.md): declare a leaf and call its generated factory.
