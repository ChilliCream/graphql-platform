---
title: "Losing a Condition"
description: "See when a condition that a Foam step has checked still holds, and what to do when Foam asks for the check again."
---

A condition belongs to the exact value for which it was established, not to the ID of the project. Two lookups with the same ID can return different versions of the same project, so Foam treats the results as two separate values.

This table shows when a condition still holds after a check:

| After the check, you                                  | Still checked?                                                |
| ----------------------------------------------------- | ------------------------------------------------------------- |
| use the same value under another `let` name           | Yes                                                           |
| replace the error of the check with `MapError`        | Yes                                                           |
| return the checked value from the operation           | Yes, for the caller                                           |
| make a changed copy with `project with { ... }`       | No, [make the copy in a step](#make-a-changed-copy-in-a-step) |
| load the project a second time                        | No                                                            |
| use the project that `Rename` returns                 | No                                                            |
| turn the denial into a success with `OrElse`          | [No](#ignored-denials-and-skipped-checks)                     |
| skip the check with the method `When`                 | [No](#ignored-denials-and-skipped-checks)                     |
| ignore the `bool` that the check returns              | [No](#answers-that-do-not-count)                              |
| change that `bool` with `Map`                         | [No](#the-answer-is-changed-with-map)                         |
| replace the error of the check with a `bool`          | [No](#the-answer-is-replaced-with-orelse)                     |
| assign to the name anywhere in the operation          | No, use a new name for the changed value                      |
| cast it through `object` or to an unrelated interface | No                                                            |

`MapError` is a method you can call on a step to replace the error it returns on failure.

In this example, `MapError` replaces `AccessDenied` with `ProjectNotFound` so that a read-only project is reported as missing and the caller cannot tell that it exists:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
where CanWrite(project)
    .MapError(error => error switch
    {
        AccessDenied denied => new ProjectNotFound(denied.Id),
        _ => error
    })
from renamed in Rename(project, Name)
select renamed
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => CanWrite(project)
        .MapError(error => error switch
        {
            AccessDenied denied => new ProjectNotFound(denied.Id),
            _ => error
        }))
    .Then(project => Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

A failed check still stops the operation after `MapError`, so if the operation reaches `Rename`, the `CanWrite` check has succeeded.

# Ignored denials and skipped checks

If the operation can reach `Rename` even though the check has failed or has not run, the check does not establish the condition.

`OrElse` lets you handle an expected error. In this example, it turns an `AccessDenied` error from `CanWrite` into a success and passes every other error on unchanged:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
where CanWrite(project)
    .OrElse(error => error switch { AccessDenied => Ok(), _ => error })
from renamed in Rename(project, Name) // FOAM401
select renamed
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => CanWrite(project)
        .OrElse(error => error switch { AccessDenied => Ok(), _ => error }))
    .Then(project => Rename(project, Name)) // FOAM401
```

</Fluent>
</SyntaxTabs>

The method `When` runs a step only if a `bool` is true. In the next example, the operation has an additional `bool` input called `IsExternal`. The `CanWrite` check would not run at all if this flag were false:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
where CanWrite(project).When(IsExternal)
from renamed in Rename(project, Name) // FOAM401
select renamed
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => CanWrite(project).When(IsExternal))
    .Then(project => Rename(project, Name)) // FOAM401
```

</Fluent>
</SyntaxTabs>

In both cases, `Rename` could receive a read-only project. That is why Foam rejects both operations at build time with `FOAM401`.

Remove the call to the method `When` so that `CanWrite` always runs, and let any error reach the caller.

# Answers that do not count

[HasWriteAccess](./index.md#let-the-caller-decide-with-when) returns a `bool`. Its `When = true` means that only `true` proves `Writable`. This operation runs the check but ignores `allowed`, so even a `false` answer would lead to `Rename`:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
from allowed in HasWriteAccess(project)
from renamed in Rename(project, Name) // FOAM401
select renamed
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Then(project => HasWriteAccess(project)
        .Then(allowed => Rename(project, Name))) // FOAM401
```

</Fluent>
</SyntaxTabs>

To fix [FOAM401](../diagnostics/foam401.md#the-answer-of-the-check-is-not-tested), [branch on the answer](./branches-and-loops.md#branch-on-the-answer-of-a-check) with `allowed` or `!allowed`. The method `When` doesn't count as that test.

You can give the answer another name with `let`, change an error with `MapError` or wrap the check in a transaction. In each case, you're still testing the answer the check gave.

## The answer is changed with Map

`Map` computes a new `bool`. Here `answer || IsExternal` is `true` for every external project, even a read-only one. Testing that value no longer tells you whether `HasWriteAccess` answered `true`:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
from allowed in HasWriteAccess(project)
    .Map(answer => answer || IsExternal)
where allowed ? Ok() : Error(new AccessDenied(project.Id))
from renamed in Rename(project, Name) // FOAM401
select renamed
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => HasWriteAccess(project)
        .Map(answer => answer || IsExternal)
        .Then(allowed => allowed
            ? Ok()
            : Error(new AccessDenied(project.Id))))
    .Then(project => Rename(project, Name)) // FOAM401
```

</Fluent>
</SyntaxTabs>

Even `Map(answer => !answer)` with the branches swapped gives you [FOAM401](../diagnostics/foam401.md#the-answer-of-the-check-is-not-tested). Remove `Map` and test `!allowed` directly if you want the negative branch first.

## The answer is replaced with OrElse

A busy access service can't tell you whether to allow a write. That's different from a denial. `AskForAccess` returns `Result<bool>` so it can give you either answer or fail with `AccessServiceBusy` if the service returns `null`:

```csharp
public interface IAccessService
{
    bool? CanWrite(int projectId);
}

public sealed record AccessServiceBusy;

[Step]
public readonly partial record struct AskForAccess(
    [Proves<Writable>(When = true)] Project Project)
{
    private Result<bool> Execute(IAccessService service)
        => service.CanWrite(Project.Id) is { } answer
            ? Ok(answer)
            : Error(new AccessServiceBusy());
}
```

Here `OrElse` turns `AccessServiceBusy` into `Ok(true)`. The conditional tests `allowed`, but the `true` that lets the write go ahead could have come from `OrElse` rather than the check:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
from allowed in AskForAccess(project)
    .OrElse(error => error switch
    {
        AccessServiceBusy => Ok(true),
        _ => error
    })
where allowed ? Ok() : Error(new AccessDenied(project.Id))
from renamed in Rename(project, Name) // FOAM401
select renamed
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => AskForAccess(project)
        .OrElse(error => error switch
        {
            AccessServiceBusy => Ok(true),
            _ => error
        })
        .Then(allowed => allowed
            ? Ok()
            : Error(new AccessDenied(project.Id))))
    .Then(project => Rename(project, Name)) // FOAM401
```

</Fluent>
</SyntaxTabs>

Changing the fallback to `Ok(false)` still gives you [FOAM401](../diagnostics/foam401.md#the-answer-of-the-check-is-not-tested). Foam doesn't accept a replacement answer from `OrElse`.

Remove `OrElse` to let `AccessServiceBusy` reach the caller. Now the conditional tests only answers from `AskForAccess`: `false` returns `AccessDenied`, and only `true` leads to `Rename`.

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
from allowed in AskForAccess(project)
where allowed ? Ok() : Error(new AccessDenied(project.Id))
from renamed in Rename(project, Name)
select renamed
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => AskForAccess(project)
        .Then(allowed => allowed
            ? Ok()
            : Error(new AccessDenied(project.Id))))
    .Then(project => Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

# Check the project that Rename returns

`Rename` returns a new project and does not prove `Writable` for it.

In this example, the operation renames a project twice and uses `CanWrite` to establish `Writable` on the result of the first rename before passing it to the second:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
where CanWrite(project)
from renamed in Rename(project, "Draft")
where CanWrite(renamed)
from final in Rename(renamed, Name)
select final
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => CanWrite(project))
    .Then(project => Rename(project, "Draft"))
    .Do(renamed => CanWrite(renamed))
    .Then(renamed => Rename(renamed, Name))
```

</Fluent>
</SyntaxTabs>

If `Rename` itself proved `Writable` on its return value with `[return: Proves<Writable>]`, the second check would not be needed.

# Make a changed copy in a step

When you need a changed copy of a project, make it in a step of its own. In this operation, Foam can't follow the copy made by `project with { Name = "Draft" }`, even though you check `copy` before passing it to `Rename`:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
let copy = project with { Name = "Draft" }
where CanWrite(copy)
from renamed in Rename(copy, Name) // FOAM401
select renamed
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Map(project => project with { Name = "Draft" })
    .Then(copy => CanWrite(copy)
        .Then(_ => Rename(copy, Name))) // FOAM401
```

</Fluent>
</SyntaxTabs>

The error message suggests calling `CanWrite` on the copy, but the operation already does that. This is a limitation of Foam at build time, not a mistake in the check.

Foam can establish a condition on the copy if a step returns it. Move the same `with` expression into a step called `CopyAsDraft`:

```csharp
[Step]
public readonly partial record struct CopyAsDraft(Project Project)
{
    private Project Execute() => Project with { Name = "Draft" };
}
```

The operation now checks the project that `CopyAsDraft` returns, and it builds:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
from copy in CopyAsDraft(project)
where CanWrite(copy)
from renamed in Rename(copy, Name)
select renamed
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Then(project => CopyAsDraft(project))
    .Do(copy => CanWrite(copy))
    .Then(copy => Rename(copy, Name))
```

</Fluent>
</SyntaxTabs>
