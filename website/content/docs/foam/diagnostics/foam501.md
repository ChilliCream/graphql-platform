---
title: "FOAM501"
metaTitle: "FOAM501: Missing enclosing scope - Foam"
description: "Missing enclosing scope: what this Foam build error means and how to fix it."
---

**Missing enclosing scope.** This is a build error.

# What you saw

```text wrap
'SaveProject(Id)' requires enclosing scope 'TransactionScope'. The path 'around SaveProject(Id)' does not enter that scope. Place the call inside the required scope: 'global::Projects.Steps.Transaction(SaveProject(Id))'. See https://chillicream.com/docs/foam/diagnostics/foam501 or docs/diagnostics/foam501.md in the Foam package.
```

# Why it fires

`[Pre<T>]` on a step record means that every call of the step must be inside the scope `T`. There are two ways to open it:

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
using static Projects.Steps;

namespace Projects;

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

[Step]
public readonly partial record struct BeginTransaction
{
    private IDisposable Execute(IProjectStore store) => store.Begin();
}

[Step]
public readonly partial record struct CommitTransaction
{
    private void Execute(IProjectStore store) => store.Commit();
}

[Step]
public sealed partial record Transaction<T>(IStep<T> Next)
{
    private IStep<T> Execute()
        => Using(BeginTransaction(), _ => Provide(Next, TransactionScope.Instance).Do(CommitTransaction()));
}

[Step, Pre<TransactionScope>]
public readonly partial record struct SaveProject(int Id)
{
    private void Execute(IProjectStore store) => store.Save(Id);
}
```

## The call does not enter the scope

`CreateProject` calls `SaveProject` directly.

```csharp
using Foam;
using static Projects.Steps;

namespace Projects;

[Step]
public sealed partial record CreateProject(int Id)
{
    private IStep<Unit> Execute() => SaveProject(Id);
}
```

Pass the call to the wrapper that opens the scope.

```csharp
using Foam;
using static Projects.Steps;

namespace Projects;

[Step]
public sealed partial record CreateProject(int Id)
{
    private IStep<Unit> Execute() => Transaction(SaveProject(Id));
}
```

If the callers of `CreateProject` open the transaction, declare the requirement on `CreateProject` as well. Foam then checks its callers.

```csharp
using Foam;
using static Projects.Steps;

namespace Projects;

[Step, Pre<TransactionScope>]
public sealed partial record CreateProject(int Id)
{
    private IStep<Unit> Execute() => SaveProject(Id);
}
```

## A continuation runs after the wrapper

Here the first save is inside the scope, but the second save is in a `Then` attached to the wrapper's result.

```csharp
using Foam;
using static Projects.Steps;

namespace Projects;

[Step]
public sealed partial record CreateBoth(int Id, int RelatedId)
{
    private IStep<Unit> Execute() => Transaction(SaveProject(Id)).Then(_ => SaveProject(RelatedId));
}
```

Pass the whole chain as the child so both saves run in the same scope.

```csharp
using Foam;
using static Projects.Steps;

namespace Projects;

[Step]
public sealed partial record CreateBoth(int Id, int RelatedId)
{
    private IStep<Unit> Execute() => Transaction(SaveProject(Id).Then(_ => SaveProject(RelatedId)));
}
```

## Only one branch enters the wrapper

Only the first branch opens the required scope. The second branch calls the same step without it.

```csharp
using Foam;
using static Projects.Steps;

namespace Projects;

[Step]
public sealed partial record CreateSelected(bool UsePrimary, int PrimaryId, int AlternateId)
{
    private IStep<Unit> Execute() => UsePrimary ? Transaction(SaveProject(PrimaryId)) : SaveProject(AlternateId);
}
```

Enclose the choice so the selected save always runs inside the scope.

```csharp
using Foam;
using static Projects.Steps;

namespace Projects;

[Step]
public sealed partial record CreateSelected(bool UsePrimary, int PrimaryId, int AlternateId)
{
    private IStep<Unit> Execute()
        => Transaction<Unit>(UsePrimary ? SaveProject(PrimaryId) : SaveProject(AlternateId));
}
```

## The step requires a wrapper, not the type it provides

`[Pre<InProjectSession>]` names the wrapper `InProjectSession`. Providing the `ProjectSession` directly does not run that wrapper.

```csharp
using Foam;
using static Foam.Flow;
using static Projects.Steps;

namespace Projects;

public sealed record ProjectSession(string Title);

[Step]
public sealed partial record InProjectSession(IStep<string> Next)
{
    private IStep<string> Execute() => Provide(Next, new ProjectSession("Draft"));
}

[Step, Pre<InProjectSession>]
public readonly partial record struct ReadTitle
{
    private string Execute([Scoped] ProjectSession session) => session.Title;
}

[Step]
public sealed partial record PreviewTitle
{
    private IStep<string> Execute() => Provide(ReadTitle(), new ProjectSession("Draft"));
}
```

Call the wrapper. If any `Provide` of a `ProjectSession` is good enough, declare `[Pre<ProjectSession>]` on `ReadTitle` instead.

```csharp
using Foam;
using static Foam.Flow;
using static Projects.Steps;

namespace Projects;

public sealed record ProjectSession(string Title);

[Step]
public sealed partial record InProjectSession(IStep<string> Next)
{
    private IStep<string> Execute() => Provide(Next, new ProjectSession("Draft"));
}

[Step, Pre<InProjectSession>]
public readonly partial record struct ReadTitle
{
    private string Execute([Scoped] ProjectSession session) => session.Title;
}

[Step]
public sealed partial record PreviewTitle
{
    private IStep<string> Execute() => InProjectSession(ReadTitle());
}
```

# What not to do

Do not remove `[Pre<TransactionScope>]` just to clear the error. That removes the check and leaves the work outside of the scope. Do not write `Provide(SaveProject(Id), TransactionScope.Instance)` in a use case either. It satisfies the build without a transaction, because the build checks that a `Provide` encloses the call and not what it stands for. Keep that `Provide` in `Transaction`, which begins and commits.

Do not try to switch this error off, because `NoWarn` and the severity settings have no effect on it: if one call really may run without a transaction, put a `Provide` around that call with a comment that gives the reason, where a reviewer sees it.

Do not rely on this check at run time. Only the build makes it, so an executor that runs `SaveProject` directly runs it without a scope. If the step must also fail then, give its `Execute` a `[Scoped] TransactionScope` parameter, which throws [FOAM905](./foam905.md) without the scope.

# Related

- [FOAM502: Missing scoped resource](./foam502.md): a step reads a resource that no scope of a Mocha message provides.
- [FOAM603: Message entry precondition](./foam603.md): a Mocha message cannot require an enclosing Foam scope at entry.
- [Require a scope](../wrapping-steps.md#require-a-scope).
