---
title: "FOAM408"
metaTitle: "FOAM408: When without a bool answer - Foam"
description: "When without a bool answer: what this Foam build error means and how to fix it."
---

**`When` without a `bool` answer.** This is a build error.

# What you saw

```text wrap
'CanWrite' declares 'When' on 'Project', but its value is 'Unit', not 'bool'. Remove 'When'. Success is then the proof. See https://chillicream.com/docs/foam/diagnostics/foam408 or docs/diagnostics/foam408.md in the Foam package.
```

On a return value, the message is:

```text wrap
'CreateProject' declares 'When' on its return value. 'When' applies only to an input. Remove 'When'. Success is then the proof. See https://chillicream.com/docs/foam/diagnostics/foam408 or docs/diagnostics/foam408.md in the Foam package.
```

# Why it fires

`[Proves<T>]` on an input of a leaf says that the input meets the condition after the leaf succeeds. With `When`, the answer of the leaf decides instead: `[Proves<Writable>(When = true)]` proves `Writable` only when the leaf returns `true`.

This needs a leaf whose value is a `bool`. `Execute` can return `bool` or `Result<bool>`, also in a `Task` or a `ValueTask`. The error means that the leaf has another value, such as `Unit` or `bool?`, or that `When` is on the return value of `Execute`.

Until you fix the error, the attribute proves nothing for the callers.

# How to fix it

## The leaf fails when the check fails

`CanWrite` returns an error for a read-only project. Its success is already the proof, so there is no answer to test:

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

public sealed record Project(int Id, bool IsWritable);
public sealed record AccessDenied(int Id);
public sealed class Writable;

[Step]
public readonly partial record struct CanWrite([Proves<Writable>(When = true)] Project Project)
{
    private Result<Unit> Execute() => Project.IsWritable ? Ok() : Error(new AccessDenied(Project.Id));
}
```

Remove `When`:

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

If you want the callers to decide what happens after a failed check, return a `bool` and keep `When`. The page for [FOAM409](./foam409.md) shows such a leaf and a composition that tests its answer.

## When is on the return value

`CreateProject` returns a project that is always writable:

```csharp
using Foam;

namespace Projects;

public sealed record Project(int Id, bool IsWritable);
public sealed class Writable;

[Step]
public readonly partial record struct CreateProject(int Id)
{
    [return: Proves<Writable>(When = true)]
    private Project Execute() => new(Id, true);
}
```

Remove `When`. The returned project then meets the condition whenever the step succeeds:

```csharp
using Foam;

namespace Projects;

public sealed record Project(int Id, bool IsWritable);
public sealed class Writable;

[Step]
public readonly partial record struct CreateProject(int Id)
{
    [return: Proves<Writable>]
    private Project Execute() => new(Id, true);
}
```

# What not to do

Do not remove `When` from a leaf that also succeeds when the check fails. Callers would then rely on a condition that the leaf did not find. Return an error or a `bool` for the failed check.

# Related

- [FOAM409: Proof ignores the answer](./foam409.md): a leaf returns a `bool`, but its success alone is the proof.
- [FOAM405: Attribute for the other kind of step](./foam405.md): a composition declares `Proves`.
- [Let the caller decide with When](../conditions/index.md#let-the-caller-decide-with-when).
