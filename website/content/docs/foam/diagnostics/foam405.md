---
title: "FOAM405"
metaTitle: "FOAM405: Attribute for the other kind of step - Foam"
description: "Attribute for the other kind of step: what this Foam build error means and how to fix it."
---

**Attribute for the other kind of step.** This is a build error.

# What you saw

```text wrap
'CanWrite' declares 'Ensures<Writable>' on 'Project', but it is a leaf. Foam verifies 'Ensures' only on a composition. Write 'Proves<Writable>' if the code of 'CanWrite' checks this. See https://chillicream.com/docs/foam/diagnostics/foam405 or docs/diagnostics/foam405.md in the Foam package.
```

On a composition, the message is:

```text wrap
'PrepareProject' declares 'Proves<Writable>' on 'Project', but it is a composition. Foam verifies what a composition guarantees. Write 'Ensures<Writable>'. See https://chillicream.com/docs/foam/diagnostics/foam405 or docs/diagnostics/foam405.md in the Foam package.
```

# Why it fires

Two attributes tell callers that a value meets a condition after the step succeeds. Which one a step declares depends on how Foam knows that this is true:

- `[Proves<T>]` is for a leaf, a step that does work itself. Its own code checks the condition. Foam cannot read that code and trusts it.
- `[Ensures<T>]` is for a composition, a step whose `Execute` returns an `IStep<T>`. Foam verifies the guarantee from the steps that the composition calls.

The error means that a leaf declares `Ensures`, or that a composition declares `Proves`. The same rule applies to `[return: ...]` on `Execute`.

# How to fix it

## A leaf declares Ensures

`CanWrite` checks the project in its own code, so `Ensures` is the wrong attribute:

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

public sealed record Project(int Id, bool IsWritable);
public sealed record AccessDenied(int Id);
public sealed class Writable;

[Step]
public readonly partial record struct CanWrite([Ensures<Writable>] Project Project)
{
    private Result<Unit> Execute() => Project.IsWritable ? Ok() : Error(new AccessDenied(Project.Id));
}
```

Make sure that the code really checks the condition, then declare `Proves`. The code fix of Foam makes this change. For the callers, nothing changes.

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

public sealed record Project(int Id, bool IsWritable);
public sealed record AccessDenied(int Id);
public sealed class Writable;

[Step]
public readonly partial record struct CanWrite([Proves<Writable>] Project Project)
{
    private Result<Unit> Execute() => Project.IsWritable ? Ok() : Error(new AccessDenied(Project.Id));
}
```

## A composition declares Proves

`PrepareProject` calls other steps, so Foam can verify what it guarantees:

```csharp
using Foam;
using static Foam.Flow;
using static Projects.Steps;

namespace Projects;

public sealed record Project(int Id, bool IsWritable);
public sealed record AccessDenied(int Id);
public sealed class Writable;

[Step]
public readonly partial record struct CanWrite([Proves<Writable>] Project Project)
{
    private Result<Unit> Execute() => Project.IsWritable ? Ok() : Error(new AccessDenied(Project.Id));
}

[Step]
public sealed partial record PrepareProject([Proves<Writable>] Project Project)
{
    private IStep<Unit> Execute() => CanWrite(Project);
}
```

Declare `Ensures`. If a successful path does not run the check, the build reports [FOAM402](./foam402.md).

```csharp
using Foam;
using static Foam.Flow;
using static Projects.Steps;

namespace Projects;

public sealed record Project(int Id, bool IsWritable);
public sealed record AccessDenied(int Id);
public sealed class Writable;

[Step]
public readonly partial record struct CanWrite([Proves<Writable>] Project Project)
{
    private Result<Unit> Execute() => Project.IsWritable ? Ok() : Error(new AccessDenied(Project.Id));
}

[Step]
public sealed partial record PrepareProject([Ensures<Writable>] Project Project)
{
    private IStep<Unit> Execute() => CanWrite(Project);
}
```

`[Proves(nameof(T))]`, which names a type parameter, has no counterpart for a composition. Remove it there.

# What not to do

Do not write `Proves` on a leaf that does not check anything, only to make the error go away. Callers would then rely on a condition that nobody checked.

# Related

- [FOAM402: Unproven postcondition](./foam402.md): a composition guarantees a condition that one of its paths does not establish.
- [FOAM406: Unknown type parameter name](./foam406.md): a condition names a type parameter that the step does not have.
- [Guarantee a condition from an operation](../conditions/index.md#guarantee-a-condition-from-an-operation).
