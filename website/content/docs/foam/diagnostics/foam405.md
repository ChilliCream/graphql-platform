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

Foam distinguishes a check it trusts from a guarantee it can verify:

- `[Proves<T>]` marks a check that Foam trusts. On the input of a `bool` method, it means that `true` proves the condition. A leaf can also declare `Proves`.
- `[Ensures<T>]` is for a composition, a step whose `Execute` returns an `IStep<T>`. Foam verifies that every successful path establishes the condition.

The error means that a leaf declares `Ensures`, or that a composition declares `Proves`. The same rule applies to `[return: ...]` on `Execute`.
Only `Execute` of a `[Step]` record can declare `[return: Requires<T>]`; remove it from any other declaration.

# How to fix it

## A leaf declares Ensures

`Projects.CanWrite` checks the project in its own code, so `Ensures` is the wrong attribute:

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id, bool IsWritable);
public sealed record AccessDenied(int Id);
public sealed class Writable;

public static partial class Projects
{
    [Step]
    public readonly partial record struct CanWrite([Ensures<Writable>] Project Project)
    {
        private Result<Unit> Execute() => Project.IsWritable ? Ok() : Error(new AccessDenied(Project.Id));
    }
}
```

The code fix changes only the attribute to `Proves`. To have Foam verify the guarantee instead, keep `Ensures` and make `Projects.CanWrite` a composition. Put `Proves` on the input of `IsWritable` so that Foam can check that `Projects.CanWrite` succeeds only when the method answers `true`:

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id, bool IsWritable);
public sealed record AccessDenied(int Id);
public sealed class Writable;

public static partial class Projects
{
    [Step]
    public sealed partial record CanWrite([Ensures<Writable>] Project Project)
    {
        private static bool IsWritable([Proves<Writable>] Project project) => project.IsWritable;

        private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new AccessDenied(Project.Id));
    }
}
```

## A composition declares Proves

`PrepareProject` calls other steps, so Foam can verify what it guarantees:

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id, bool IsWritable);
public sealed record AccessDenied(int Id);
public sealed class Writable;

public static partial class Projects
{
    [Step]
    public sealed partial record CanWrite([Ensures<Writable>] Project Project)
    {
        private static bool IsWritable([Proves<Writable>] Project project) => project.IsWritable;

        private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new AccessDenied(Project.Id));
    }
}

[Step]
public sealed partial record PrepareProject([Proves<Writable>] Project Project)
{
    private IStep<Unit> Execute() => Projects.CanWrite(Project);
}
```

Declare `Ensures`. If a successful path does not run the check, the build reports [FOAM402](./foam402.md).

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id, bool IsWritable);
public sealed record AccessDenied(int Id);
public sealed class Writable;

public static partial class Projects
{
    [Step]
    public sealed partial record CanWrite([Ensures<Writable>] Project Project)
    {
        private static bool IsWritable([Proves<Writable>] Project project) => project.IsWritable;

        private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new AccessDenied(Project.Id));
    }
}

[Step]
public sealed partial record PrepareProject([Ensures<Writable>] Project Project)
{
    private IStep<Unit> Execute() => Projects.CanWrite(Project);
}
```

`[Proves(nameof(T))]`, which names a type parameter, has no counterpart for a composition. Remove it there.

## A private method declares a condition

Remove `Requires`, `Ensures` or `Proves` from a private `IStep<T>` method. Foam tracks conditions through its body as part of the operation's plan. Declare conditions on the operation or on the `[Step]` records it calls.

A private `Result<T>` method called from a plan does not prove conditions on its inputs. To prove a condition with a private method, return `bool` and use its answer in the plan.

# What not to do

Use `Proves` only where the code checks the condition. A method that always returns `true` would let callers rely on a check that never happened.

# Related

- [FOAM402: Unproven postcondition](./foam402.md): a composition guarantees a condition that one of its paths does not establish.
- [FOAM406: Unknown type parameter name](./foam406.md): a condition names a type parameter that the step does not have.
- [Guarantee a condition from an operation](../conditions/index.md#guarantee-a-condition-from-an-operation).
