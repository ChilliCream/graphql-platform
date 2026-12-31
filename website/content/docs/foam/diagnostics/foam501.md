---
title: "FOAM501"
metaTitle: "FOAM501: Missing enclosing scope - Foam"
description: "Missing enclosing scope: what this Foam build error means and how to fix it."
---

**Missing enclosing scope.** This is a build error.

# What you saw

```text wrap
'Projects.Write.Save(Id)' requires enclosing scope 'TransactionScope'. The path 'around Projects.Write.Save(Id)' does not enter that scope. Place the call inside the required scope: 'global::ProjectTracker.Operators.Transaction(Projects.Write.Save(Id))'. See https://chillicream.com/docs/foam/diagnostics/foam501 or docs/diagnostics/foam501.md in the Foam package.
```

# Why it fires

`[Requires<T>]` on a step record means that every call of the step must be inside the scope `T`. Put the attribute on a group to require that scope for every step in the group, including steps you add later. There are two ways to open it:

- `Provide(child, value)` opens the scope of the type of `value` for `child`. A wrapper that provides a `T` around its child opens the scope too, and it can be generic.
- If `T` is itself a wrapper that is not generic, only that wrapper opens the scope.

The scope covers the child, not work that runs after it or in another branch.

The message suggests the wrappers that open the scope. If it suggests none, use `Provide` with a value of the type, unless the type is a wrapper.

# How to fix it

Save these shared declarations in one file. Compile it with one composition below at a time.

```csharp
using System;
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public interface IProjectStore
{
    IDisposable Begin();
    void Commit();
    void Save(int id);
}

public sealed class TransactionScope
{
    private TransactionScope() { }

    public static TransactionScope Instance { get; } = new();
}

public static partial class Transactions
{
    [Step]
    public readonly partial record struct Begin
    {
        private IDisposable Execute(IProjectStore store) => store.Begin();
    }
}

public static partial class Transactions
{
    [Step]
    public readonly partial record struct Commit
    {
        private void Execute(IProjectStore store) => store.Commit();
    }
}

public static partial class Operators
{
    [Step]
    public sealed partial record Transaction<T>(IStep<T> Next)
    {
        private IStep<T> Execute()
            => Using(Transactions.Begin(), _ => Provide(Next, TransactionScope.Instance).Do(Transactions.Commit()));
    }
}

public static partial class Projects
{
    [Requires<TransactionScope>]
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Save(int Id)
        {
            private void Execute(IProjectStore store) => store.Save(Id);
        }
    }
}
```

## The call does not enter the scope

`CreateProject` calls `Projects.Write.Save` directly.

```csharp
using Foam;

namespace ProjectTracker;

[Step]
public sealed partial record CreateProject(int Id)
{
    private IStep<Unit> Execute() => Projects.Write.Save(Id);
}
```

Pass the call to the wrapper that opens the scope.

```csharp
using Foam;

namespace ProjectTracker;

[Step]
public sealed partial record CreateProject(int Id)
{
    private IStep<Unit> Execute() => Operators.Transaction(Projects.Write.Save(Id));
}
```

If the callers of `CreateProject` open the transaction, declare the requirement on `CreateProject` as well. Foam then checks its callers.

```csharp
using Foam;

namespace ProjectTracker;

[Step, Requires<TransactionScope>]
public sealed partial record CreateProject(int Id)
{
    private IStep<Unit> Execute() => Projects.Write.Save(Id);
}
```

## A continuation runs after the wrapper

Here the first save is inside the scope, but the second save is in a `Then` attached to the wrapper's result.

```csharp
using Foam;

namespace ProjectTracker;

[Step]
public sealed partial record CreateBoth(int Id, int RelatedId)
{
    private IStep<Unit> Execute() => Operators.Transaction(Projects.Write.Save(Id)).Then(_ => Projects.Write.Save(RelatedId));
}
```

Pass the whole chain as the child so both saves run in the same scope.

```csharp
using Foam;

namespace ProjectTracker;

[Step]
public sealed partial record CreateBoth(int Id, int RelatedId)
{
    private IStep<Unit> Execute() => Operators.Transaction(Projects.Write.Save(Id).Then(_ => Projects.Write.Save(RelatedId)));
}
```

## Only one branch enters the wrapper

Only the first branch opens the required scope. The second branch calls the same step without it.

```csharp
using Foam;

namespace ProjectTracker;

[Step]
public sealed partial record CreateSelected(bool UsePrimary, int PrimaryId, int AlternateId)
{
    private IStep<Unit> Execute() => UsePrimary ? Operators.Transaction(Projects.Write.Save(PrimaryId)) : Projects.Write.Save(AlternateId);
}
```

Enclose the choice so the selected save always runs inside the scope.

```csharp
using Foam;

namespace ProjectTracker;

[Step]
public sealed partial record CreateSelected(bool UsePrimary, int PrimaryId, int AlternateId)
{
    private IStep<Unit> Execute()
        => Operators.Transaction<Unit>(UsePrimary ? Projects.Write.Save(PrimaryId) : Projects.Write.Save(AlternateId));
}
```

## The step requires a wrapper, not the type it provides

`[Requires<Operators.InProjectSession>]` names the wrapper `Operators.InProjectSession`. Providing the `ProjectSession` directly does not run that wrapper.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record ProjectSession(string Title);

public static partial class Operators
{
    [Step]
    public sealed partial record InProjectSession(IStep<string> Next)
    {
        private IStep<string> Execute() => Provide(Next, new ProjectSession("Draft"));
    }
}

public static partial class Projects
{
    [Step, Requires<Operators.InProjectSession>]
    public readonly partial record struct ReadTitle
    {
        private string Execute([Scoped] ProjectSession session) => session.Title;
    }
}

[Step]
public sealed partial record PreviewTitle
{
    private IStep<string> Execute() => Provide(Projects.ReadTitle(), new ProjectSession("Draft"));
}
```

Call the wrapper. If any `Provide` of a `ProjectSession` is good enough, declare `[Requires<ProjectSession>]` on `Projects.ReadTitle` instead.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record ProjectSession(string Title);

public static partial class Operators
{
    [Step]
    public sealed partial record InProjectSession(IStep<string> Next)
    {
        private IStep<string> Execute() => Provide(Next, new ProjectSession("Draft"));
    }
}

public static partial class Projects
{
    [Step, Requires<Operators.InProjectSession>]
    public readonly partial record struct ReadTitle
    {
        private string Execute([Scoped] ProjectSession session) => session.Title;
    }
}

[Step]
public sealed partial record PreviewTitle
{
    private IStep<string> Execute() => Operators.InProjectSession(Projects.ReadTitle());
}
```

# What not to do

Do not remove `[Requires<TransactionScope>]` just to clear the error. That removes the check and leaves the work outside of the scope. Do not write `Provide(Projects.Write.Save(Id), TransactionScope.Instance)` in a use case either. It satisfies the build without a transaction, because the build checks that a `Provide` encloses the call and not what it stands for. Keep that `Provide` in `Operators.Transaction`, which begins and commits.

Do not try to switch this error off. If one call really may run without a transaction, put a `Provide` around that call with a comment that gives the reason, where a reviewer sees it.

Do not rely on this check at run time. Only the build makes it, so an executor that runs `Projects.Write.Save` directly runs it without a scope. If the step must also fail then, give its `Execute` a `[Scoped] TransactionScope` parameter, which throws [FOAM905](./foam905.md) without the scope.

# Related

- [FOAM502: Missing scoped resource](./foam502.md): a step reads a resource that no scope of a Mocha message provides.
- [FOAM603: Message entry precondition](./foam603.md): a Mocha message cannot require an enclosing Foam scope at entry.
- [Require a scope](../wrapping-steps.md#require-a-scope).
