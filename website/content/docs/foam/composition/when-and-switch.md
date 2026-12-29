---
title: "When and Switch"
description: "Run a Foam step only if a condition is true, or choose the next step with a C# conditional or switch expression."
---

`Choice<T>` gives the steps in a C# conditional expression (`?:`) or a `switch` expression a common type. The expression chooses which step runs. To run a step or skip it, use `When`.

# When

`When` runs a step only if a condition is true. The condition comes first, as in an `if`.

In this example, `NotifyOwner` is a step that sends a message to the project's owner. The operation has a `bool` input called `Notify` that controls whether the message is sent:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
where When(Notify, NotifyOwner(project))
select project
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => When(Notify, NotifyOwner(project)))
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
from project in GetProjectById(Id)
where CanWrite(project)
from result in Choice<Project>(project.Name == Name
    ? Ok(project)
    : Rename(project, Name))
select result
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => CanWrite(project))
    .Then(project => Choice<Project>(project.Name == Name
        ? Ok(project)
        : Rename(project, Name)))
```

</Fluent>
</SyntaxTabs>

`Ok(project)` is a step that does no work and returns `project` as its value.

`Choice<Project>` tells C# that both branches are steps that return a `Project`. The steps themselves have different types: `Ok(project)` returns a `Result<Project>`, while `Rename(project, Name)` returns a `Rename`. Write `<Project>` explicitly. Without it, C# cannot infer the type from these two steps and reports `CS0411`.

`Choice` only names the common type. The conditional expression still chooses the step, and Foam can still see every step in both branches.

You can give C# the same information with a cast around the expression, `(IStep<Project>)(...)`, or an explicit return type on the lambda, `IStep<Project> (project) => ...`.

# Choose between several steps

Use a C# `switch` expression to choose between more than two steps.

In this example, the operation has an input named `Change`, an enum with three possible values: `Rename`, `Archive` and `Keep`. The step `Archive(project)` saves the project as archived and returns it. For `Keep`, the operation returns the project unchanged.

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
where CanWrite(project)
from result in Choice<Project>(Change switch
{
    Change.Rename => Rename(project, Name),
    Change.Archive => Archive(project),
    _ => Ok(project)
})
select result
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => CanWrite(project))
    .Then(project => Choice<Project>(Change switch
    {
        Change.Rename => Rename(project, Name),
        Change.Archive => Archive(project),
        _ => Ok(project)
    }))
```

</Fluent>
</SyntaxTabs>

# Return an error from a branch

You can pair `Error(...)` with `Ok(project)` without `Choice`. You cannot pair `Error(...)` with a step such as `Rename(project, Name)` because C# cannot convert `Error(...)` to `IStep<Project>`.

With `Choice<Project>`, the compiler points to the whole conditional expression rather than the branch that returns the error: `CS1503: cannot convert from 'target-typed conditional expression' to 'Foam.IStep<Project>'`.

Write a small [step](../writing-steps.md) that returns the error and call it in that branch instead.

# Handle a missing value

A step that returns `Project?` passes either a project or `null` to the next step. If every caller needs the project, return an error in the leaf, as `GetProjectById` does. If callers handle a missing project differently, let each operation decide what to do with `null`.

This lookup returns `null` when the store has no project with the given ID:

```csharp
[Step]
public readonly partial record struct FindProjectById(int Id)
{
    private Project? Execute(ProjectStore store) => store.Find(Id);
}
```

## Return an error

`IfNull` turns a `null` value into an expected error and passes any other value to the next step. Here the operation counts members only if the lookup finds a project:

<SyntaxTabs>
<Linq>

```csharp
from project in FindProjectById(Id).IfNull(() => Error(new ProjectNotFound(Id)))
from members in CountMembers(project.Id)
select members
```

</Linq>
<Fluent>

```csharp
FindProjectById(Id)
    .IfNull(() => Error(new ProjectNotFound(Id)))
    .Then(project => CountMembers(project.Id))
```

</Fluent>
</SyntaxTabs>

After `IfNull`, `project` is no longer nullable. Foam lists `ProjectNotFound` as an error of the operation. The lambda runs only when the lookup returns `null`.

Use `IfNull` when `null` is the only problem. If the operation also needs to distinguish a read-only project from a writable one, use a `switch` expression:

```csharp
public sealed record ProjectLocked(int Id);

[Step]
public sealed partial record OpenProject(int Id)
{
    private IStep<Project> Execute()
        => FindProjectById(Id).Then(project => project switch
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
        => FindProjectById(Id).Map(project => project ?? Unknown);
}
```

## Run a fallback step

If the fallback takes work, put that work in a step. This leaf creates a project and saves it in the store:

```csharp
[Step]
public readonly partial record struct CreateProject(int Id, string Name)
{
    private Project Execute(ProjectStore store)
    {
        var project = new Project(Id, Name, Writable: true);
        store.Save(project);
        return project;
    }
}
```

Run `CreateProject` only when the lookup returns `null`. Otherwise, keep the existing project without saving it again:

<SyntaxTabs>
<Linq>

```csharp
from found in FindProjectById(Id)
from project in Choice<Project>(found is null
    ? CreateProject(Id, Name)
    : Ok(found))
select project
```

</Linq>
<Fluent>

```csharp
FindProjectById(Id)
    .Then(project => Choice<Project>(project is null
        ? CreateProject(Id, Name)
        : Ok(project)))
```

</Fluent>
</SyntaxTabs>
