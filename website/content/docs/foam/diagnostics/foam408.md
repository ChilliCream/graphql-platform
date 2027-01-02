---
title: "FOAM408"
metaTitle: "FOAM408: Proof without a bool answer - Foam"
description: "Proof without a bool answer: what this Foam build error means and how to fix it."
---

**Proof without a `bool` answer.** This is a build error.

# What you saw

```text wrap
'IsWritableAsync' declares 'Proves' on 'project', but it returns 'Task<bool>', not 'bool'. Declare it on an input of a method or leaf that returns 'bool'. See https://chillicream.com/docs/foam/diagnostics/foam408 or docs/diagnostics/foam408.md in the Foam package.
```

On a leaf, the message is about `When`:

```text wrap
'CanWrite' declares 'When' on 'Project', but its value is 'Unit', not 'bool'. Remove 'When'. Success is then the proof. See https://chillicream.com/docs/foam/diagnostics/foam408 or docs/diagnostics/foam408.md in the Foam package.
```

On the return value of a leaf, it is:

```text wrap
'CreateProject' declares 'When' on its return value. 'When' applies only to an input. Remove 'When'. Success is then the proof. See https://chillicream.com/docs/foam/diagnostics/foam408 or docs/diagnostics/foam408.md in the Foam package.
```

# Why it fires

`[Proves<T>]` on an input of a method says that the input meets the condition when the method returns `true`. Foam follows only the answer of a method that returns exactly `bool`. The attribute has no effect, and is this error, in these places:

- on an input of a method with another return type, such as `Task<bool>`, `bool?` or `void`
- on a `ref` or `out` input, because the method can replace the value
- on a `params` input, because C# can put the values into a new array
- on an input of a delegate, an indexer, a lambda, a local function or a constructor
- as `[param: Proves<T>]` on the value of a `set`, `init`, `add` or `remove` accessor
- on the receiver of an extension block that also has a member that is no method returning `bool`, or a static method, which does not take the receiver
- as `[return: Proves<T>]` on a method that is no step

`[Proves<T>]` on an input of a leaf says that the input meets the condition after the leaf succeeds. With `When`, the answer of the leaf decides instead: `[Proves<Writable>(When = true)]` proves `Writable` only when the leaf returns `true`.

This needs a leaf whose value is a `bool`. `Execute` can return `bool` or `Result<bool>`, also in a `Task` or a `ValueTask`. On a leaf, the error means that it has another value, such as `Unit` or `bool?`, or that `When` is on the return value of `Execute`.

Until you fix the error, the attribute proves nothing for the callers.

# How to fix it

## The method does not return a bool

`IsWritableAsync` has to wait for its answer, so it returns a `Task<bool>`:

```csharp
using System.Threading.Tasks;
using Foam;

namespace Projects;

public sealed record Project(int Id);
public sealed class Writable;

public interface IProjectAccess
{
    Task<bool> CanWriteAsync(int id);
}

public static class ProjectRules
{
    public static Task<bool> IsWritableAsync([Proves<Writable>] this Project project, IProjectAccess access)
        => access.CanWriteAsync(project.Id);
}
```

Write a check that waits as a leaf. Its `Execute` can return a `Task<bool>`, and `When = true` says which answer counts:

```csharp
using System.Threading.Tasks;
using Foam;

namespace Projects;

public sealed record Project(int Id);
public sealed class Writable;

public interface IProjectAccess
{
    Task<bool> CanWriteAsync(int id);
}

[Step]
public readonly partial record struct HasWriteAccess([Proves<Writable>(When = true)] Project Project)
{
    private Task<bool> Execute(IProjectAccess access) => access.CanWriteAsync(Project.Id);
}
```

If the method does not have to wait, let it return a `bool` and keep the attribute. For a lambda, a local function or another place from the list above, move the check into such a method. Replace a `params` input with an input for the one value that the method checks, and move a static method into an extension block without `Proves`. [Check with a method](../conditions/index.md#check-with-a-method) shows how to test its answer.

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
    private Result<Unit> Execute()
    {
        return Project.IsWritable ? Ok() : Error(new AccessDenied(Project.Id));
    }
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
