---
title: "Composition"
description: "Combine Foam steps into an operation, and find the function that runs steps in order, in a loop, at the same time or after an error."
---

Composition means combining steps into an operation, where you describe which step comes next and which values it receives. A call such as `Projects.GetById(Id)` looks like a normal method call, but it creates a step and does not load anything yet. The steps run when you pass the operation to an executor.

You can write operations as LINQ queries or as chains of method calls (the Fluent style).

A [private method on the operation](../writing-steps.md#name-a-part-with-a-private-method) can name part of the work. Return `Result<T>` for a calculation that can fail, or `IStep<T>` for a part of the plan that calls steps.

# Run steps in order

The `Execute` method of an operation returns a single expression that describes the steps in the order they run.

Here, `Projects.GetById` loads a project, `Projects.CanWrite` checks whether it can be edited, and `Projects.Write.Rename` saves the new name and returns the updated project.

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record RenameProject(int Id, string Name)
{
    private IStep<Project> Execute()
        => from project in Projects.GetById(Id)
           where Projects.CanWrite(project)
           from renamed in Projects.Write.Rename(project, Name)
           select renamed;
}
```

</Linq>
<Fluent>

```csharp
[Step]
public sealed partial record RenameProject(int Id, string Name)
{
    private IStep<Project> Execute()
        => Projects.GetById(Id)
            .Do(project => Projects.CanWrite(project))
            .Then(project => Projects.Write.Rename(project, Name));
}
```

</Fluent>
</SyntaxTabs>

Both `where` and `Do` run the check and keep the loaded project so that it can be passed to `Projects.Write.Rename`. Unlike in other LINQ queries, `where` does not filter a collection here. It expects a step such as `Projects.CanWrite(project)`, not a Boolean expression such as `project.Writable`.

The first error stops the operation and becomes its result unless you [handle it](../errors/index.md) within the operation. If `Projects.CanWrite` returns `AccessDenied`, for example, `Projects.Write.Rename` never runs.

<FoamVisual name="then" caption="If Projects.CanWrite denies access, Projects.Write.Rename never runs." />

## LINQ and method calls

You can mix LINQ and fluent method calls in the same operation.

| What you want                                                              | LINQ                                                                                 | Fluent                                                               |
| -------------------------------------------------------------------------- | ------------------------------------------------------------------------------------ | -------------------------------------------------------------------- |
| Run a step and use its value                                               | `from renamed in Projects.Write.Rename(project, Name)`                               | `.Then(x => Projects.Write.Rename(x, Name))`                         |
| Run a check and keep the value                                             | `where Projects.CanWrite(project)`                                                   | `.Do(x => Projects.CanWrite(x))`                                     |
| [Turn a missing value into an error](./when-and-switch.md#return-an-error) | `from project in Projects.FindById(Id).IfNull(() => Error(new ProjectNotFound(Id)))` | `Projects.FindById(Id).IfNull(() => Error(new ProjectNotFound(Id)))` |
| Compute a value                                                            | `select project.Name`                                                                | `.Map(x => x.Name)`                                                  |

`select project.Name` computes a value, just like `Map`. A `select` that holds a step, such as `select Projects.Write.Rename(project, Name)`, runs it and returns its value.

The examples on the pages of this section leave out the record and its `Execute` method and show only the expression it returns. Use `using static Foam.Flow;` for Foam's own methods. Call a shared step through its group. To pass a step to `Then`, use a lambda such as `project => Projects.NotifyOwner(project)`. A nested type on its own is not a C# method group.

# Steps with the same name

Two groups can each have a `CanWrite` step. The group name tells you which check runs. Within a group, give each step its own name.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id, bool Writable);
public sealed record ProjectLocked(int Id);
public sealed record Initiative(int Id, bool Writable);
public sealed record InitiativeLocked(int Id);

public static partial class Projects
{
    [Step]
    public readonly partial record struct CanWrite(Project Project)
    {
        private Result<Unit> Execute()
            => Project.Writable ? Ok() : Error(new ProjectLocked(Project.Id));
    }
}

public static partial class Initiatives
{
    [Step]
    public readonly partial record struct CanWrite(Initiative Initiative)
    {
        private Result<Unit> Execute()
            => Initiative.Writable ? Ok() : Error(new InitiativeLocked(Initiative.Id));
    }
}

[Step]
public sealed partial record CanLink(Project Project, Initiative Initiative)
{
    private IStep<Unit> Execute()
        => Projects.CanWrite(Project).Then(_ => Initiatives.CanWrite(Initiative));
}
```

`CanLink` can return `ProjectLocked` from the first check or `InitiativeLocked` from the second.

# All functions

Each name links to its explanation and examples.

| Function                                            | What it does                                                 |
| --------------------------------------------------- | ------------------------------------------------------------ |
| [`Then`](./then-do-map.md#then)                     | Runs the next step and continues with its value              |
| [`Do`](./then-do-map.md#do)                         | Runs a step and keeps the value from before it               |
| [`Map`](./then-do-map.md#map)                       | Computes a value without running a step                      |
| [`When`](./when-and-switch.md#when)                 | Runs a step only if a condition is true                      |
| [`ForEach`](./for-each.md)                          | Runs a step for every item, one after the other              |
| [`ParallelForEach`](./when-all.md#parallelforeach)  | Runs a step for every item and lets the items overlap        |
| [`WhenAll`](./when-all.md)                          | Lets two to four steps overlap                               |
| [`OrElse`](../errors/handling-errors.md#orelse)     | Runs another step after an expected error                    |
| [`MapError`](../errors/handling-errors.md#maperror) | Replaces an expected error with another one                  |
| [`Validate`](../errors/handling-errors.md#validate) | Runs all its steps and collects their errors                 |
| [`Retry`](../errors/retry.md)                       | Runs a step again after an expected error                    |
| [`Timeout`](../errors/timeout.md)                   | Requests cancellation of a step that takes too long          |
| [`Using`](../resources/index.md#using)              | Opens a resource, runs steps with it and releases it         |
| [`Provide`](../resources/transactions.md#provide)   | Makes a resource available to a step and the steps inside it |
| [`Finally`](../resources/index.md#finally)          | Runs a cleanup step at the end, even after an error          |

`Then`, `Do` and `Map` have their own [LINQ keywords](#linq-and-method-calls). You call the other functions in the same way in both styles, so in a LINQ query they appear inside a `from` or `where` line.

A C# `?:` or `switch` expression chooses which step runs next. See [Choose between two steps](./when-and-switch.md#choose-between-two-steps).
