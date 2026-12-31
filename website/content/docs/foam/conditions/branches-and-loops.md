---
title: "Branches and Loops"
description: "Place a check so that Foam sees it on every path: in a conditional expression, in ForEach and on the values from WhenAll."
---

An operation can choose between steps, repeat them or let them overlap. This page shows where the check has to go in each case, so that the condition holds when a step such as `Projects.Write.Rename` requires it.

# Check a value in a branch

Every path to `Projects.Write.Rename` must establish the condition for the project being renamed.

In this example, the operation renames the project only if its name is different from the requested name. Otherwise, `Ok(project)` returns the project without doing any work. The check runs before the choice:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.CanWrite(project)
select project.Name == Name
    ? Ok(project)
    : Projects.Write.Rename(project, Name)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanWrite(project))
    .Then(project => project.Name == Name
        ? Ok(project)
        : Projects.Write.Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

A check before the choice covers every later use of the same project, both inside the branches and after the choice. It does not cover a different project that a branch loads or returns.

Since only `Projects.Write.Rename` requires the condition in this operation, you can move the check into the branch that calls it:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
select project.Name == Name
    ? Ok(project)
    : Projects.CanWrite(project).Then(_ => Projects.Write.Rename(project, Name))
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => project.Name == Name
        ? Ok(project)
        : Projects.CanWrite(project).Then(_ => Projects.Write.Rename(project, Name)))
```

</Fluent>
</SyntaxTabs>

If a read-only project already has the requested name, the first version returns `AccessDenied`, while the second version returns the project.

If a step after the choice requires a condition, every branch that leads to that step must establish the condition for the project it passes on. The same rules apply to a `switch` expression.

# Branch on the answer of a check

[HasWriteAccess](./index.md#let-the-caller-decide-with-when) answers with a `bool` instead of returning an error. Its `When = true` means that only the branch where `allowed` is `true` can rely on `Writable`. Put `Projects.Write.Rename` in that branch and use `Ok(project)` in the other to return a read-only project unchanged:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
from allowed in Projects.HasWriteAccess(project)
select allowed
    ? Projects.Write.Rename(project, Name)
    : Ok(project)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => Projects.HasWriteAccess(project)
        .Then(allowed => allowed
            ? Projects.Write.Rename(project, Name)
            : Ok(project)))
```

</Fluent>
</SyntaxTabs>

If you want to return an error first, test `!allowed`. This time you can put `Projects.Write.Rename` after the conditional. The error stops the operation, so the only path that continues is the one where `allowed` was `true`. Every later step can rely on `Writable` for this project.

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
from allowed in Projects.HasWriteAccess(project)
where !allowed ? Error(new AccessDenied(project.Id)) : Ok()
from renamed in Projects.Write.Rename(project, Name)
select renamed
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.HasWriteAccess(project)
        .Then(allowed => !allowed
            ? Error(new AccessDenied(project.Id))
            : Ok()))
    .Then(project => Projects.Write.Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

## Combine the answer with another test

`allowed && project.Name != Name` expresses both requirements for a rename: you have access and the name would change. The first branch runs only if both are `true`, so `Projects.Write.Rename` can rely on `Writable` there:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
from allowed in Projects.HasWriteAccess(project)
select allowed && project.Name != Name
    ? Projects.Write.Rename(project, Name)
    : Ok(project)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => Projects.HasWriteAccess(project)
        .Then(allowed => allowed && project.Name != Name
            ? Projects.Write.Rename(project, Name)
            : Ok(project)))
```

</Fluent>
</SyntaxTabs>

The order of the tests does not matter, and you can add more of them with `&&`. The second branch proves nothing about the project. It runs if you have no access, but also if you have access and the name stays the same.

With `||`, one test is enough to reach the first branch. Here `IsExternal` is a `bool` input of the operation. If it is `true`, a read-only project would reach `Projects.Write.Rename`, so Foam reports [FOAM401](../diagnostics/foam401.md#the-answer-of-the-check-is-not-tested):

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
from allowed in Projects.HasWriteAccess(project)
select allowed || IsExternal
    ? Projects.Write.Rename(project, Name) // FOAM401
    : Ok(project)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => Projects.HasWriteAccess(project)
        .Then(allowed => allowed || IsExternal
            ? Projects.Write.Rename(project, Name) // FOAM401
            : Ok(project)))
```

</Fluent>
</SyntaxTabs>

A comparison such as `allowed == true` or a `switch` on the answer does not count either.

In the version with `&&`, `Projects.HasWriteAccess` runs for every project. If you want to ask for access only when the name would change, compare the names first and run the check in the other branch:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
select project.Name == Name
    ? Ok(project)
    : Projects.HasWriteAccess(project)
        .Then(allowed => allowed
            ? Projects.Write.Rename(project, Name)
            : Ok(project))
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => project.Name == Name
        ? Ok(project)
        : Projects.HasWriteAccess(project)
            .Then(allowed => allowed
                ? Projects.Write.Rename(project, Name)
                : Ok(project)))
```

</Fluent>
</SyntaxTabs>

With a public `Writable` condition, you can [call the method directly](./index.md#check-with-a-method) outside the group. With `&&`, C# calls it only when the name would change. If `Writable` is private, call `Projects.CanWrite(project)` instead.

```csharp
public static partial class Projects
{
    public sealed class Writable;

    public static bool IsWritable([Proves<Writable>] this Project project)
        => project.Writable;
}
```

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
select project.Name != Name && project.IsWritable()
    ? Projects.Write.Rename(project, Name)
    : Ok(project)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => project.Name != Name && project.IsWritable()
        ? Projects.Write.Rename(project, Name)
        : Ok(project))
```

</Fluent>
</SyntaxTabs>

# Check each item in a loop

When each item needs its own check, put the check inside the loop. In this example, `ForEach` goes through the list of project IDs in `Ids`. For each ID, it loads the project, checks whether it can be written to and renames it.

<SyntaxTabs>
<Linq>

```csharp
ForEach(Ids, id =>
    from project in Projects.GetById(id)
    where Projects.CanWrite(project)
    from renamed in Projects.Write.Rename(project, Name)
    select renamed)
```

</Linq>
<Fluent>

```csharp
ForEach(Ids, id => Projects.GetById(id)
    .Do(project => Projects.CanWrite(project))
    .Then(project => Projects.Write.Rename(project, Name)))
```

</Fluent>
</SyntaxTabs>

If the check denies access to one of the projects, `ForEach` stops with that error. Any projects that have already been renamed stay renamed.

A check inside the loop counts only for the current item, not for the next one. It does not count after the loop either, because the list may be empty and the check may never have run. A value that was checked before entering the loop, however, still counts as checked inside it.

The same rules about where a check counts apply to `ParallelForEach`, where the asynchronous work on several items can overlap.

# Check a value from WhenAll

`WhenAll` runs a group of steps whose waiting times can overlap. To check a value from the group, give it a name, then use that name for the check and for every step that relies on it.

In this example, the group loads a project with `Projects.GetById` and counts its members with `Projects.CountMembers`, another step of your application. In LINQ, `both` is a tuple with the two results, and `let` gives the project its name. In the fluent version, each result is a lambda parameter. The rename does not need the count, so the lambdas ignore it with `_`:

<SyntaxTabs>
<Linq>

```csharp
from both in WhenAll(Projects.GetById(Id), Projects.CountMembers(Id))
let project = both.Item1
where Projects.CanWrite(project)
from renamed in Projects.Write.Rename(project, Name)
select renamed
```

</Linq>
<Fluent>

```csharp
WhenAll(Projects.GetById(Id), Projects.CountMembers(Id))
    .Do((project, _) => Projects.CanWrite(project))
    .Then((project, _) => Projects.Write.Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

Take the project out of the tuple only once. Foam treats every `both.Item1` as a new value, so the check on `project` does not count for the second one, and this version does not build:

```csharp
from both in WhenAll(Projects.GetById(Id), Projects.CountMembers(Id))
let project = both.Item1
where Projects.CanWrite(project)
from renamed in Projects.Write.Rename(both.Item1, Name) // FOAM401
select renamed
```

A step in the group can also prove a condition on the value it returns. That condition is lost when you take the value out of the tuple. Use `Do` and `Then` with separate lambda parameters to keep it, also inside a LINQ query.

A step inside `WhenAll` cannot rely on a check performed by another step in the same group, because that check may not have finished yet. Once the whole group has succeeded, its checks count for the steps that follow.
