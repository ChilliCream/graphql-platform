---
title: "FOAM403"
metaTitle: "FOAM403: Condition without an establishing step - Foam"
description: "Condition without an establishing step: what this Foam build error means and how to fix it."
---

**Condition without an establishing step.** This is a build error.

# What you saw

```text wrap
'Projects.Write.Save(project)' requires 'Writable' on input 'Project' with value 'project'. No visible step establishes it on 'Project'. Add a leaf check with '[Proves<Writable>] Project Project' that fails when the check fails. Start with '[Step] partial record CheckWritable([Proves<Writable>] Project Project)'. Compose it before 'Projects.Write.Save(project)'. Do not declare Proves without implementing the check. See https://chillicream.com/docs/foam/diagnostics/foam403 or docs/diagnostics/foam403.md in the Foam package.
```

# Why it fires

A composition reaches a call without the fact required by `[Requires<T>]`, and Foam finds no visible step that establishes the fact on a compatible value. Without such a check, Foam has no step it can use as proof that the value meets the precondition. If a compatible check exists but the composition does not run it on that value before the call, Foam reports [FOAM401](./foam401.md) instead.

For a precondition declared in source, Foam reports once at `Requires<T>` and links to the first failing argument. If the precondition comes from a referenced assembly, Foam reports at each failing argument instead. For an omitted argument, the call itself marks the missing value.

# How to fix it

Use these declarations for the first two examples:

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(bool IsWritable);
public sealed class Writable;
public sealed record AccessDenied;

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public sealed partial record Save([Requires<Writable>] Project Project)
        {
            private Result<Project> Execute() => Ok(Project);
        }
    }
}
```

## No step declares the fact

`Projects.Write.Save` requires `Writable`, but there is no step that checks it.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

[Step]
public sealed partial record SaveProject(Project Project)
{
    private IStep<Project> Execute() => Ok(Project).Then(project => Projects.Write.Save(project));
}
```

Add a `CheckWritable` composition with `[Ensures<Writable>]` on its input. Foam trusts a `true` answer from `IsWritable` because of `[Proves<Writable>]` and checks that `CheckWritable` succeeds only on that answer. Run the check with `Do` so that `Projects.Write.Save` receives the same project and runs only if the check succeeds.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

[Step]
public sealed partial record CheckWritable([Ensures<Writable>] Project Project)
{
    private static bool IsWritable([Proves<Writable>] Project project) => project.IsWritable;

    private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new AccessDenied());
}

[Step]
public sealed partial record SaveProject(Project Project)
{
    private IStep<Project> Execute()
        => Ok(Project).Do(project => new CheckWritable(project)).Then(project => Projects.Write.Save(project));
}
```

## A step declares the fact on a different type

`CheckFolderWritable` can establish `Writable` on a `Folder`. That does not establish it on the `Project` passed to `Projects.Write.Save`.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Folder(bool IsWritable);

[Step]
public sealed partial record CheckFolderWritable([Ensures<Writable>] Folder Folder)
{
    private static bool IsWritable([Proves<Writable>] Folder folder) => folder.IsWritable;

    private IStep<Unit> Execute() => IsWritable(Folder) ? Ok() : Error(new AccessDenied());
}

[Step]
public sealed partial record SaveProject(Project Project)
{
    private IStep<Project> Execute() => Ok(Project).Then(project => Projects.Write.Save(project));
}
```

If the check was meant for projects, change its input and check the project's permission before saving. If the folder check is needed elsewhere, keep it and add the project check separately.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

[Step]
public sealed partial record CheckProjectWritable([Ensures<Writable>] Project Project)
{
    private static bool IsWritable([Proves<Writable>] Project project) => project.IsWritable;

    private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new AccessDenied());
}

[Step]
public sealed partial record SaveProject(Project Project)
{
    private IStep<Project> Execute()
        => Ok(Project).Do(project => new CheckProjectWritable(project)).Then(project => Projects.Write.Save(project));
}
```

## The call uses an unchecked default

Use these declarations for both versions of `ReserveDefault`:

```csharp
using Foam;
using static Foam.Flow;

namespace Orders;

public sealed class Positive;
public sealed record InvalidQuantity(int Quantity);

public static partial class Orders
{
    public static partial class Write
    {
        [Step]
        public sealed partial record Reserve([Requires<Positive>] int Quantity = 1)
        {
            private Result<int> Execute() => Ok(Quantity);
        }
    }
}
```

Omitting the quantity supplies `1`, but it does not establish `Positive`. No step can check that fact yet.

```csharp
using Foam;

namespace Orders;

[Step]
public sealed partial record ReserveDefault
{
    private IStep<int> Execute() => Orders.Write.Reserve();
}
```

Add the check, bind `1` to a name, and pass the checked quantity explicitly to `Orders.Write.Reserve`.

```csharp
using Foam;
using static Foam.Flow;

namespace Orders;

[Step]
public sealed partial record CheckPositive([Ensures<Positive>] int Quantity)
{
    private static bool IsPositive([Proves<Positive>] int quantity) => quantity > 0;

    private IStep<Unit> Execute() => IsPositive(Quantity) ? Ok() : Error(new InvalidQuantity(Quantity));
}

[Step]
public sealed partial record ReserveDefault
{
    private IStep<int> Execute() => Ok(1).Do(quantity => new CheckPositive(quantity)).Then(quantity => Orders.Write.Reserve(quantity));
}
```

# What not to do

Keep `[Requires<T>]` on the step that needs the condition. Do not add a method with `[Proves<T>]` that always returns `true`. Foam trusts the answer, so the build could pass even for a read-only project.

# Related

- [FOAM401: Missing input condition](./foam401.md): a compatible check exists, but the composition has not established the fact on the value it passes.
- [FOAM402: Unproven postcondition](./foam402.md): a composition guarantees a fact without establishing it on every successful path.
- [FOAM404: Unnamed postcondition argument](./foam404.md): a check has no named value to attach its fact to.
- [FOAM405: Attribute for the other kind of step](./foam405.md): a leaf declares `Ensures`, or a composition declares `Proves`.
- [Conditions](../conditions/index.md): keep a check with the value it protects.
