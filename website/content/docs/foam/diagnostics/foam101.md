---
title: "FOAM101"
metaTitle: "FOAM101: Invalid step record declaration - Foam"
description: "Invalid step record declaration: what this Foam build error means and how to fix it."
---

**Invalid step record declaration.** This is a build error.

# What you saw

```text wrap
'ReadProjectId' has an invalid step declaration. Found 'public sealed record ReadProjectId(int Id)'. Declare it as a concrete partial record: 'partial record ReadProjectId(int Id)'. See https://chillicream.com/docs/foam/diagnostics/foam101 or docs/diagnostics/foam101.md in the Foam package.
```

# Why it fires

A `[Step]` must be a concrete, non-file-local `partial` record class or `readonly partial record struct`. Foam adds the step interface and execution members in a separate source file. A step can be declared directly in a namespace or inside a group. Every type that encloses a grouped step must be a non-generic `partial` class or record class and cannot be a step itself.

# How to fix it

Compile each example on its own. Replace the wrong declaration with the corrected one rather than adding both to the project.

## The type is not a record

A regular class or struct is not a record, even if it is `partial`. This includes `ref struct`, which cannot be a record; keep any ref-like work inside `Execute` rather than making the step itself ref-like.

```csharp
using Foam;

[Step]
public sealed partial class ReadProjectId(int id)
{
    private Result<int> Execute() => Flow.Ok(id);
}
```

Use a record and put the input in its positional parameter list.

```csharp
using Foam;

[Step]
public sealed partial record ReadProjectId(int Id)
{
    private Result<int> Execute() => Flow.Ok(Id);
}
```

## The record is missing `partial`

```csharp
using Foam;

[Step]
public sealed record ReadProjectId(int Id)
{
    private Result<int> Execute() => Flow.Ok(Id);
}
```

Add `partial` so the generated declaration can extend the same type. Keep the existing accessibility and `sealed` modifier.

```csharp
using Foam;

[Step]
public sealed partial record ReadProjectId(int Id)
{
    private Result<int> Execute() => Flow.Ok(Id);
}
```

## A containing class is not partial

```text wrap
'ProjectQueries.ReadProjectId' is inside 'ProjectQueries', which is not partial. Declare it as 'public static partial class ProjectQueries'. See https://chillicream.com/docs/foam/diagnostics/foam101 or docs/diagnostics/foam101.md in the Foam package.
```

```csharp
using Foam;

public static class ProjectQueries
{
    [Step]
    public sealed partial record ReadProjectId(int Id)
    {
        private Result<int> Execute() => Flow.Ok(Id);
    }
}
```

Add `partial` to the containing class and to any other classes that enclose the step.

```csharp
using Foam;

public static partial class ProjectQueries
{
    [Step]
    public sealed partial record ReadProjectId(int Id)
    {
        private Result<int> Execute() => Flow.Ok(Id);
    }
}
```

## A containing type cannot hold steps

A struct, interface, generic class or another step cannot serve as a group. Move the step into a non-generic partial class or record class, or declare it directly in a namespace.

## The record is abstract

```csharp
using Foam;

[Step]
public abstract partial record ReadProjectId(int Id)
{
    private Result<int> Execute() => Flow.Ok(Id);
}
```

Make the step concrete. If you need an abstract base record, leave it unmarked and put `[Step]` on the concrete step instead.

```csharp
using Foam;

[Step]
public sealed partial record ReadProjectId(int Id)
{
    private Result<int> Execute() => Flow.Ok(Id);
}
```

## The record is file-local

```csharp
using Foam;

[Step]
file sealed partial record ReadProjectId(int Id)
{
    private Result<int> Execute() => Flow.Ok(Id);
}
```

Replace `file` with `internal` if the step should stay inside its assembly. A file-local type cannot be extended from the generated file.

```csharp
using Foam;

[Step]
internal sealed partial record ReadProjectId(int Id)
{
    private Result<int> Execute() => Flow.Ok(Id);
}
```

## The record struct is mutable

```csharp
using Foam;

[Step]
public partial record struct ReadProjectId(int Id)
{
    private Result<int> Execute() => Flow.Ok(Id);
}
```

Add `readonly` to the record struct.

```csharp
using Foam;

[Step]
public readonly partial record struct ReadProjectId(int Id)
{
    private Result<int> Execute() => Flow.Ok(Id);
}
```

# What not to do

Do not remove `[Step]` just to silence the error. Without that marker, Foam does not generate the step or its factory.

# Related

- [Your first Foam step](../first-step.md): declare a step and call its generated factory.
- [FOAM102: Invalid Execute member](./foam102.md): the record does not have one supported `Execute` method.
- [FOAM104: Non-positional step input storage](./foam104.md): a constructor or member bypasses the record's positional inputs.
- [FOAM107: Reserved step member name](./foam107.md) and [FOAM108: Reserved step type name](./foam108.md): a name is reserved for generated code.
- [FOAM602: Multiple message interfaces](./foam602.md) and [FOAM603: Message entry precondition](./foam603.md): a Mocha step has an invalid message contract or requires a fact at entry.
