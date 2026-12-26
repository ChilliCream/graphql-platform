---
title: "When and Switch"
description: "Run a Foam step only if a condition is true, or choose the next step with a C# conditional or switch expression."
---

`When` runs a step or skips it. To choose between several steps, use a normal C# conditional expression (`?:`) or a `switch` expression.

# When

`When` runs a step only if a condition is true.

In this example, `NotifyOwner` is a step that sends a message to the project's owner. The operation has a `bool` input called `Notify` that controls whether the message is sent:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
where NotifyOwner(project).When(Notify)
select project
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => NotifyOwner(project).When(Notify))
```

</Fluent>
</SyntaxTabs>

If `Notify` is false, the message is not sent and the operation continues. A notification that fails still stops the operation.

## Steps you can use

`When` works on any step or operation of type `IStep<Unit>`, where `Unit` is Foam's type for no value. If the step returns a value, use [`?:`](#choose-between-two-steps) to say which value the operation continues with when the step does not run.

Do not use `When` on a check that a later step [requires](../conditions/losing-a-condition.md). The check might be skipped, so the build fails.

# Choose between two steps

A normal C# conditional expression (`?:`) chooses which step runs next.

This example skips the save when the project already has the requested name:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
where CanWrite(project)
from result in (IStep<Project>)(project.Name == Name
    ? Ok(project)
    : Rename(project, Name))
select result
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => CanWrite(project))
    .Then(IStep<Project> (project) => project.Name == Name
        ? Ok(project)
        : Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

`Ok(project)` is a step that does no work and returns `project` as its value.

The two branches have different C# types, so the code only compiles if you specify their common type, `IStep<Project>`. In LINQ, you write this as a cast around the conditional expression. In the fluent version, you write it as the return type of the lambda, before its parameter.

# Choose between several steps

Use a C# `switch` expression to choose between more than two steps.

In this example, the operation has an input named `Change`, an enum with three possible values: `Rename`, `Archive` and `Keep`. The step `Archive(project)` saves the project as archived and returns it. For `Keep`, the operation returns the project unchanged.

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
where CanWrite(project)
from result in (IStep<Project>)(Change switch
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
    .Then(IStep<Project> (project) => Change switch
    {
        Change.Rename => Rename(project, Name),
        Change.Archive => Archive(project),
        _ => Ok(project)
    })
```

</Fluent>
</SyntaxTabs>

# Return an error from a branch

You can pair `Error(...)` with `Ok(project)`, but not with a step such as `Rename(project, Name)`, because C# cannot convert `Error(...)` to `IStep<Project>`. When another branch runs a step, write a small [step](../writing-steps.md) that returns the error and call it in that branch.
