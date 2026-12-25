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
| skip the check with `When`                            | [No](#ignored-denials-and-skipped-checks)                     |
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

`When` runs a step only if a `bool` is true. In the next example, the operation has an additional `bool` input called `IsExternal`. The `CanWrite` check would not run at all if this flag were false:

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

Instead, let any error from `CanWrite` reach the caller and run the check without `When`.

# Check the project that Rename returns

`Rename` returns a new project and does not promise `Writable` for it.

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

If `Rename` itself promised `Writable` on its return value with `[return: Proves<Writable>]`, the second check would not be needed.

# Make a changed copy in a step

When you need a changed copy of a project, make it in a step of its own. Foam cannot track a copy that the operation makes with `let` or `Map`, so not even a check on the copy helps. This operation does not build:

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
