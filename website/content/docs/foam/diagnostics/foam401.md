---
title: "FOAM401"
metaTitle: "FOAM401: Missing input condition - Foam"
description: "FOAM401 means that Foam cannot verify a required condition on every path to a step. Read the message, find the cause and fix it."
---

The build error FOAM401 means that Foam cannot verify a required [condition](../conditions/index.md) on every path to a step call.

In the examples on this page, `Rename` saves a project under a new name and requires the condition `Writable` for that project. A successful `CanWrite` check establishes `Writable` for the project it checks.

The error message begins like this:

```text wrap
error FOAM401: 'Rename(project, Name)' requires 'Writable' on input 'Project' with value 'project'.
```

`Project` is the name of the input of `Rename`, while `project` is the value that the operation passes to that input.

Follow `project` back from the call to `Rename`. `CanWrite` has to succeed for that same value on every path to the call. The sections below show what can be wrong.

# The check is missing

If your operation passes the project straight from `GetProjectById` to `Rename`, run `CanWrite` between the two, as in this example:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
where CanWrite(project)
from renamed in Rename(project, Name)
select renamed
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => CanWrite(project))
    .Then(project => Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

Both `where` and `Do` run a check and continue with the same project if it succeeds.

If the project is read-only, `CanWrite` returns an `AccessDenied` error to the caller, and `Rename` does not run.

# The check ran on a different project

A check establishes a condition only for the exact value it receives. In this example, `CanWrite` checks the loaded `project`. The operation then creates a copy with the ID `7` and passes `copy` to `Rename`:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
where CanWrite(project)
let copy = project with { Id = 7 }
from renamed in Rename(copy, Name) // FOAM401
select renamed
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => CanWrite(project))
    .Map(project => project with { Id = 7 })
    .Then(copy => Rename(copy, Name)) // FOAM401
```

</Fluent>
</SyntaxTabs>

A copy could also have a different value for the project's `Writable` property, which `CanWrite` reads. Foam does not look at which property was changed, so the successful check on the original does not count for the copy.

## Check a changed copy

Adding `where CanWrite(copy)` to the operation above does not remove the error, because Foam cannot track a value made with `let` or `Map`. It can track a value that a step returns, so create the copy in a step:

```csharp
[Step]
public readonly partial record struct CopyProject(Project Project)
{
    private Project Execute() => Project with { Id = 7 };
}
```

This operation builds:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
from copy in CopyProject(project)
where CanWrite(copy)
from renamed in Rename(copy, Name)
select renamed
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Then(project => CopyProject(project))
    .Do(copy => CanWrite(copy))
    .Then(copy => Rename(copy, Name))
```

</Fluent>
</SyntaxTabs>

`CanWrite` reads the `Writable` flag copied from the original project. It does not look in the store, so the check tells you nothing about whether a stored project with the ID `7` may be changed. If you want to rename that project, load it with `GetProjectById` and check it instead.

# The denial is turned into a success

`OrElse` lets you handle an expected error from a step. In this example, it turns the `AccessDenied` error from `CanWrite` into a success by returning `Ok()`:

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

A read-only project could now reach `Rename`, so Foam rejects the operation. Remove the `OrElse` call so that the caller receives `AccessDenied` and `Rename` does not run.

# The check does not always run

`When` runs a step only if a condition is true. In this example, it runs `CanWrite` only if `IsExternal`, a `bool` input of the operation, is true:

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

If `IsExternal` is false, `CanWrite` does not run and `Rename` would receive an unchecked project. To fix the error, remove `When` so that the check always runs.

The [Conditions](../conditions/index.md) page explains where a check counts in branches, in loops and in groups of steps.
