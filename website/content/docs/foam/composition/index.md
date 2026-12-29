---
title: "Composition"
description: "Combine Foam steps into an operation, and find the function that runs steps in order, in a loop, at the same time or after an error."
---

Composition means combining steps into an operation, where you describe which step comes next and which values it receives. A call such as `GetProjectById(Id)` looks like a normal method call, but it creates a step and does not load anything yet. The steps run when you pass the operation to an executor.

You can write operations as LINQ queries or as chains of method calls (the Fluent style).

# Run steps in order

The `Execute` method of an operation returns a single expression that describes the steps in the order they run.

Here, `GetProjectById` loads a project, `CanWrite` checks whether it can be edited, and `Rename` saves the new name and returns the updated project.

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record RenameProject(int Id, string Name)
{
    private IStep<Project> Execute()
        => from project in GetProjectById(Id)
           where CanWrite(project)
           from renamed in Rename(project, Name)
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
        => GetProjectById(Id)
            .Do(project => CanWrite(project))
            .Then(project => Rename(project, Name));
}
```

</Fluent>
</SyntaxTabs>

Both `where` and `Do` run the check and keep the loaded project so that it can be passed to `Rename`. Unlike in other LINQ queries, `where` does not filter a collection here. It expects a step such as `CanWrite(project)`, not a Boolean expression such as `project.Writable`.

The first error stops the operation and becomes its result unless you [handle it](../errors/index.md) within the operation. If `CanWrite` returns `AccessDenied`, for example, `Rename` never runs.

<FoamVisual name="then" caption="If CanWrite denies access, Rename never runs." />

## LINQ and method calls

You can mix LINQ and fluent method calls in the same operation.

| What you want                                                              | LINQ                                                                               | Fluent                                                             |
| -------------------------------------------------------------------------- | ---------------------------------------------------------------------------------- | ------------------------------------------------------------------ |
| Run a step and use its value                                               | `from renamed in Rename(project, Name)`                                            | `.Then(x => Rename(x, Name))`                                      |
| Run a check and keep the value                                             | `where CanWrite(project)`                                                          | `.Do(x => CanWrite(x))`                                            |
| [Turn a missing value into an error](./when-and-switch.md#return-an-error) | `from project in FindProjectById(Id).IfNull(() => Error(new ProjectNotFound(Id)))` | `FindProjectById(Id).IfNull(() => Error(new ProjectNotFound(Id)))` |
| Compute a value                                                            | `select project.Name`                                                              | `.Map(x => x.Name)`                                                |

`select project.Name` computes a value, just like `Map`. A `select` that holds a step, such as `select Rename(project, Name)`, runs it and returns its value.

The examples on the pages of this section leave out the record and its `Execute` method and show only the expression it returns. They use `using static Foam.Flow;` for Foam's own methods and `using static Projects.Steps;` for the steps. Foam generates the `Steps` class in the namespace of your steps, so replace `Projects` with that namespace in your own project.

# Steps with the same name

Steps in different namespaces can have the same name. C# picks one by the types of the arguments, as it does for overloaded methods. It does not matter whether the steps are in your project or in a referenced one. The operation gets the errors and conditions of that step only.

Here, `Projects` and `Initiatives` each have a `CanWrite` step for their own type:

```csharp
using Foam;
using static Foam.Flow;
using static Initiatives.Steps;
using static Projects.Steps;

namespace Projects
{
    public sealed record Project(int Id, bool Writable);
    public sealed record ProjectLocked(int Id);

    [Step]
    public readonly partial record struct CanWrite(Project Project)
    {
        private Result<Unit> Execute()
            => Project.Writable ? Ok() : Error(new ProjectLocked(Project.Id));
    }
}

namespace Initiatives
{
    public sealed record Initiative(int Id, bool Writable);
    public sealed record InitiativeLocked(int Id);

    [Step]
    public readonly partial record struct CanWrite(Initiative Initiative)
    {
        private Result<Unit> Execute()
            => Initiative.Writable ? Ok() : Error(new InitiativeLocked(Initiative.Id));
    }
}

namespace Planning
{
    [Step]
    public sealed partial record CanLink(Projects.Project Project, Initiatives.Initiative Initiative)
    {
        private IStep<Unit> Execute()
            => CanWrite(Project).Then(_ => CanWrite(Initiative));
    }
}
```

The first call runs the check of `Projects` and the second one the check of `Initiatives`, so `CanLink` can return `ProjectLocked` or `InitiativeLocked`.

Put all `using static` lines for steps in one place, best as `global using static` in one file. If you import `Projects.Steps` at the top of the file and `Initiatives.Steps` inside the namespace, the closer import hides the other one, and `CanWrite(Project)` no longer compiles.

If two steps also take the same inputs, name the namespace in the call, as in `Projects.Steps.CanWrite(project)`. A call that fits both steps fails the build with [FOAM202](../diagnostics/foam202.md).

# All functions

Each name links to its explanation and examples.

| Function                                                  | What it does                                                 |
| --------------------------------------------------------- | ------------------------------------------------------------ |
| [`Then`](./then-do-map.md#then)                           | Runs the next step and continues with its value              |
| [`Do`](./then-do-map.md#do)                               | Runs a step and keeps the value from before it               |
| [`Map`](./then-do-map.md#map)                             | Computes a value without running a step                      |
| [`When`](./when-and-switch.md#when)                       | Runs a step only if a condition is true                      |
| [`Choice`](./when-and-switch.md#choose-between-two-steps) | Gives the branches of `?:` or `switch` a common type         |
| [`ForEach`](./for-each.md)                                | Runs a step for every item, one after the other              |
| [`ParallelForEach`](./when-all.md#parallelforeach)        | Runs a step for every item and lets the items overlap        |
| [`WhenAll`](./when-all.md)                                | Lets two to four steps overlap                               |
| [`OrElse`](../errors/handling-errors.md#orelse)           | Runs another step after an expected error                    |
| [`MapError`](../errors/handling-errors.md#maperror)       | Replaces an expected error with another one                  |
| [`Validate`](../errors/handling-errors.md#validate)       | Runs all its steps and collects their errors                 |
| [`Retry`](../errors/retry.md)                             | Runs a step again after an expected error                    |
| [`Timeout`](../errors/timeout.md)                         | Requests cancellation of a step that takes too long          |
| [`Using`](../resources/index.md#using)                    | Opens a resource, runs steps with it and releases it         |
| [`Provide`](../resources/transactions.md#provide)         | Makes a resource available to a step and the steps inside it |
| [`Finally`](../resources/index.md#finally)                | Runs a cleanup step at the end, even after an error          |

`Then`, `Do` and `Map` have their own [LINQ keywords](#linq-and-method-calls). You call the other functions in the same way in both styles, so in a LINQ query they appear inside a `from` or `where` line.

A C# `?:` or `switch` expression chooses which step runs next. If the steps have different types, wrap the expression in [`Choice<T>`](./when-and-switch.md#choose-between-two-steps).
