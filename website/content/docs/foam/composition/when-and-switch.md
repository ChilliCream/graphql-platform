---
title: "When and Switch"
description: "Run a Foam step only if a condition is true, or choose the next step with a C# conditional or switch expression."
---

A C# conditional expression (`?:`) or a `switch` expression chooses which step runs. To run a step or skip it, use `When`.

# When

`When` runs a step only if a condition is true. The condition comes first, as in an `if`.

In this example, `Projects.NotifyOwner` is a step that sends a message to the project's owner. The operation has a `bool` input called `Notify` that controls whether the message is sent:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
from _ in When(Notify, Projects.NotifyOwner(project))
select project
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => When(Notify, Projects.NotifyOwner(project)))
```

</Fluent>
</SyntaxTabs>

If `Notify` is false, the message is not sent and the operation continues. A notification that fails still stops the operation.

## Steps you can use

The step inside `When` must be of type `IStep<Unit>`, where `Unit` is Foam's type for no value. If the step returns a value, use [`?:`](#choose-between-two-steps) to say which value the operation continues with when the step does not run.

`When` skips the step, but the inputs that you pass to it can still be computed, even if the condition is false. If an input only exists when the condition is true, use [`?:`](#choose-between-two-steps). It computes only the inputs of the branch that runs, and that branch can also use a variable from a pattern in the condition.

Do not use `When` on a check that a later step [requires](../conditions/losing-a-condition.md). The check might be skipped, so the build fails.

# Choose between two steps

A normal C# conditional expression (`?:`) chooses which step runs next.

This example skips the save when the project already has the requested name:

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

`Ok(project)` is a step that does no work and returns `project` as its value. `Projects.Write.Rename(project, Name)` returns a `Project` too, so C# accepts both branches.

# Choose between several steps

Use a C# `switch` expression to choose between more than two steps.

In this example, the operation has an input named `Change`, an enum with three possible values: `Projects.Write.Rename`, `Projects.Write.Archive` and `Keep`. The step `Projects.Write.Archive(project)` saves the project as archived and returns it. For `Keep`, the operation returns the project unchanged.

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.CanWrite(project)
select Change switch
{
    Change.Rename => Projects.Write.Rename(project, Name),
    Change.Archive => Projects.Write.Archive(project),
    _ => Ok(project)
}
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanWrite(project))
    .Then(project => Change switch
    {
        Change.Rename => Projects.Write.Rename(project, Name),
        Change.Archive => Projects.Write.Archive(project),
        _ => Ok(project)
    })
```

</Fluent>
</SyntaxTabs>

# Return an error from a branch

Return `Error(...)` from a branch to stop the operation with an expected error. Here `Projects.HasWriteAccess` checks whether the project is writable. If it answers `false`, the operation returns `ProjectLocked` instead of running `Projects.Write.Rename`:

```csharp
public sealed record ProjectLocked(int Id);
```

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
from allowed in Projects.HasWriteAccess(project)
select allowed
    ? Ok(Projects.Write.Rename(project, Name))
    : Error(new ProjectLocked(project.Id))
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => Projects.HasWriteAccess(project)
        .Then(allowed => allowed
            ? Ok(Projects.Write.Rename(project, Name))
            : Error(new ProjectLocked(project.Id))))
```

</Fluent>
</SyntaxTabs>

C# needs one type for all branches. In [Choose between two steps](#choose-between-two-steps), `Ok(project)` provides it: `Result<Project>`. A generated step that returns a `Project` converts to that type.

If the branches have different types and none returns a value with `Ok(...)`, wrap one step: `Ok(Projects.Write.Rename(project, Name))` runs the step and takes its result. You do not have to remember this, because the build reports [FOAM230](../diagnostics/foam230.md) and offers the fix.

Use `Ok(step)` only in a branch or as the result of an operation. In `Map` or `let`, nothing would run the step, so the build fails with [FOAM205](../diagnostics/foam205.md).

# Handle a missing value

A step that returns `Project?` passes either a project or `null` to the next step. If every caller needs the project, return an error in the leaf, as `Projects.GetById` does. If callers handle a missing project differently, let each operation decide what to do with `null`.

This lookup returns `null` when the store has no project with the given ID:

```csharp
public static partial class Projects
{
    [Step]
    public readonly partial record struct FindById(int Id)
    {
        private Project? Execute(ProjectStore store) => store.Find(Id);
    }
}
```

## Return an error

`IfNull` turns a `null` value into an expected error and passes any other value to the next step. Here the operation counts members only if the lookup finds a project:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.FindById(Id).IfNull(() => Error(new ProjectNotFound(Id)))
from members in Projects.CountMembers(project.Id)
select members
```

</Linq>
<Fluent>

```csharp
Projects.FindById(Id)
    .IfNull(() => Error(new ProjectNotFound(Id)))
    .Then(project => Projects.CountMembers(project.Id))
```

</Fluent>
</SyntaxTabs>

After `IfNull`, `project` is no longer nullable. Foam lists `ProjectNotFound` as an error of the operation. The lambda runs only when the lookup returns `null`.

Use `IfNull` when `null` is the only problem. If the operation also needs to distinguish a read-only project from a writable one, use a `switch` expression:

```csharp
[Step]
public sealed partial record OpenProject(int Id)
{
    private IStep<Project> Execute()
        => Projects.FindById(Id).Then(project => project switch
        {
            null => Error(new ProjectNotFound(Id)),
            { Writable: false } => Error(new ProjectLocked(Id)),
            _ => Ok(project)
        });
}
```

## Use a fallback value

When the caller supplies a fallback project, use `??` to return it in place of `null`. Here `Unknown` is the fallback:

```csharp
[Step]
public sealed partial record FindProjectOrDefault(int Id, Project Unknown)
{
    private IStep<Project> Execute()
        => Projects.FindById(Id).Map(project => project ?? Unknown);
}
```

## Run a fallback step

If the fallback takes work, put that work in a step. This leaf creates a project and saves it in the store:

```csharp
public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Create(int Id, string Name)
        {
            private Project Execute(ProjectStore store)
            {
                var project = new Project(Id, Name, Writable: true);
                store.Save(project);
                return project;
            }
        }
    }
}
```

Run `Projects.Write.Create` only when the lookup returns `null`. Otherwise, keep the existing project without saving it again:

<SyntaxTabs>
<Linq>

```csharp
from found in Projects.FindById(Id)
select found is null
    ? Projects.Write.Create(Id, Name)
    : Ok(found)
```

</Linq>
<Fluent>

```csharp
Projects.FindById(Id)
    .Then(project => project is null
        ? Projects.Write.Create(Id, Name)
        : Ok(project))
```

</Fluent>
</SyntaxTabs>
