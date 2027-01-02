---
title: "FOAM409"
metaTitle: "FOAM409: Proof ignores the answer - Foam"
description: "Proof ignores the answer: what this Foam build warning means and how to fix it."
---

**Proof ignores the answer.** This is a build warning. Your build still succeeds.

# What you saw

```text wrap
'HasWriteAccess' returns a 'bool', but success alone proves 'Writable' on 'Project', also when the answer is 'false'. Write 'When = true' if the answer decides. See https://chillicream.com/docs/foam/diagnostics/foam409 or docs/diagnostics/foam409.md in the Foam package.
```

# Why it fires

`[Proves<T>]` on an input of a leaf says that the input meets the condition after the leaf succeeds. A leaf that returns `false` has succeeded too. If the `bool` is the result of the check, callers can then use a value that did not pass it, and the build does not notice.

# How to fix it

## The answer is the result of the check

`Projects.HasWriteAccess` returns `false` for a read-only project, but its attribute proves `Writable` for that project too:

```csharp
using Foam;

namespace ProjectTracker;

public sealed record Project(int Id, bool IsWritable);
public sealed class Writable;

public static partial class Projects
{
    [Step]
    public readonly partial record struct HasWriteAccess([Proves<Writable>] Project Project)
    {
        private bool Execute() => Project.IsWritable;
    }
}
```

Write `When = true`. A composition then has to test the answer in a conditional before it can rely on `Writable`, as `CanWrite` does here:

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
    public readonly partial record struct HasWriteAccess([Proves<Writable>(When = true)] Project Project)
    {
        private bool Execute() => Project.IsWritable;
    }
}

[Step]
public sealed partial record CanWrite([Ensures<Writable>] Project Project)
{
    private IStep<Unit> Execute()
        => Projects.HasWriteAccess(Project)
            .Then(allowed => allowed ? Ok() : Error(new AccessDenied(Project.Id)));
}
```

If the answer `false` is the good one, as in a leaf called `IsReadOnly`, write `When = false`.

Foam follows a test of the answer in a conditional: `allowed ? ... : ...`, `!allowed ? ... : ...` or `allowed && ... ? ... : ...`. [FOAM401](./foam401.md#the-answer-of-the-check-is-not-tested) lists what does not count.

## The condition holds for both answers

The `bool` can also say something else. `LockProject` locks the project in any case and answers whether it was unlocked before:

```csharp
using System.Collections.Generic;
using Foam;

namespace ProjectTracker;

public sealed record Project(int Id);
public sealed class Locked;

public sealed class ProjectLocks
{
    public HashSet<int> Ids { get; } = [];
}

[Step]
public readonly partial record struct LockProject([Proves<Locked>] Project Project)
{
    private bool Execute(ProjectLocks locks) => locks.Ids.Add(Project.Id);
}
```

Success really is the proof here, so suppress the warning for this step:

```csharp
using System.Collections.Generic;
using Foam;

namespace ProjectTracker;

public sealed record Project(int Id);
public sealed class Locked;

public sealed class ProjectLocks
{
    public HashSet<int> Ids { get; } = [];
}

#pragma warning disable FOAM409 // The project is locked for both answers.
[Step]
public readonly partial record struct LockProject([Proves<Locked>] Project Project)
{
    private bool Execute(ProjectLocks locks) => locks.Ids.Add(Project.Id);
}
#pragma warning restore FOAM409
```

# Related

- [FOAM408: Proof without a bool answer](./foam408.md): a leaf declares `When`, but its value is not a `bool`.
- [FOAM402: Unproven postcondition](./foam402.md): a composition guarantees a condition that one of its paths does not establish.
- [Let the caller decide with When](../conditions/index.md#let-the-caller-decide-with-when).
