---
name: foam
description: Use when writing, naming, splitting, composing, running, testing or observing Foam steps in C#, moving controllers, endpoints, resolvers, handlers or services to steps, scoping a resource or a transaction, or fixing a FOAM diagnostic. Signs of Foam in a codebase are `[Step]` records inside partial classes, `IStep<T>`, `StepExecutor`, `IStepExecutor` and diagnostic ids that start with FOAM.
---

# Foam

Foam cuts a use case into **steps**. A step is a record marked `[Step]` that describes one operation. The build generates the rest of the record and checks how the steps fit together: which errors a caller has to handle and which checks must run after a lookup or before a write. There are two kinds:

- A **leaf** does the work. Its `Execute` method is ordinary C# and returns a value or an error.
- A **composition** describes a **plan** in one expression of type `IStep<T>`. Foam checks the plan at build time and follows it when the step runs.

## Group shared steps by entity

- Put commands and queries at the top level. Create them with `new RenameProject(id, name)`, even in another operation.
- Nest shared steps in a `partial` class such as `Projects`. Every containing class must be `partial`; `static` is optional. Give each step in a group a distinct name. No overloads. Split a group across files in one project only.
- Call the generated factory as `Projects.GetById(id)`. It creates a step but runs nothing. A nested step is private by default. Create private steps with `new` inside their group or operation. Use `internal` to share within the project or `public` across projects.
- Put changes in the innermost group `Write`. Put `[Requires<TransactionScope>]` on that class if every step inside needs the scope. No step can opt out. Keep permissions on step inputs.
- Keep a condition private to its group if only that group may prove it. A `bool` method proves a private condition only inside the group. Outside, run the check step.
- Use one namespace for operations and groups, not an entity name. A namespace called `Projects` hides the group. Avoid nested groups that hide top-level groups and local groups that hide imported ones.
- Keep shared operators such as `Write(work)` in `Operators`. Only for these, add `global using static ProjectTracker.OperatorsExtensions;`. Foam's own operators, `Ok` and `Error` come from `Foam.Flow`.

These blocks form one `net11.0` project with implicit usings, `Foam` and `Microsoft.Extensions.DependencyInjection`. Most [other pages](#open-the-page-for-your-task) add files to it.

```csharp
// Model.cs
global using Foam;
global using static Foam.Flow;
namespace ProjectTracker;
public sealed record Project(int Id, string Name, bool IsWritable);
public sealed record ProjectNotFound(int Id);
public sealed record AccessDenied(int Id);
public sealed class Writable;
public sealed class ProjectStore
{
    private readonly Dictionary<int, Project> _projects = new() { [1] = new(1, "Draft", true), [2] = new(2, "Locked", false) };
    public Project? Find(int id) => _projects.GetValueOrDefault(id);
    public Task<Project> SaveAsync(Project project, CancellationToken cancellationToken) => Task.FromResult(_projects[project.Id] = project);
}
```

## Decide what is a step

- **Read the use case as a sequence of actions.** Load the records, check access, make the change and return the result. A filtered list can be one leaf. Run a lookup directly only if it has no requirements. If most callers check permission on the result itself, [require that check](conditions.md) with `[return: Requires<Authorized>]` on `Execute`.
- **Keep one change together.** Load any inputs it needs, such as a count of open tasks, before the change. Split actions that need different permissions or make sense on their own. If a step only repeats a model rule or needs a filler word like `CloseOpenProject`, reconsider the split.
- **Give each rule one home.** Check access in a step and require the proof on the write. Let the model enforce its limits and valid state changes. Map its rejections to errors. Before an irreversible effect, check the same model rule first. See [refactoring](refactoring.md).
- **Keep calculations in C#.** Use a method or `.Map(project => project.Name.Trim())`. Use a step for a lookup, a check, a change, a save or a call to another system. Name a check that only validates input `Check<Condition>` and return an error without declaring a fact. A composition describes the plan in one expression. Its `Execute` takes no parameters.

## Write a leaf

```csharp
// GetById.cs
namespace ProjectTracker;
public static partial class Projects
{
    [Step]
    public readonly partial record struct GetById(int Id)
    {
        private Result<Project> Execute(ProjectStore store)
            => store.Find(Id) is { } project ? Ok(project) : Error(new ProjectNotFound(Id));
    }
}
```

A step is a record with exactly one `Execute` method, and that method is private, because only Foam calls it. Keep the generated constructor and properties, and put input handling in `Execute`. Use `sealed partial record`. A leaf can also be a `readonly partial record struct` unless a lambda, such as an EF Core filter, reads its inputs.

An input such as the signed-in user or an ID is a positional parameter of the record. A service or the `CancellationToken` is a parameter of `Execute` on the leaf that uses it, see [running](running.md). A resource that a surrounding step opened, such as a transaction, is a `[Scoped]` parameter of `Execute`, see [resources](resources.md).

| The leaf      | `Execute` returns                                                                                                          |
| ------------- | -------------------------------------------------------------------------------------------------------------------------- |
| Can fail      | `Result<T>`, as `Ok(value)` or `Error(error)`. With no value, `Result<Unit>` and `Ok()`: `Unit` is the type of "no value". |
| Cannot fail   | `T`, or `void`                                                                                                             |
| Waits for I/O | A `Task` or `ValueTask` of the same type, such as `Task<Result<T>>`, or a plain `Task`                                     |

Use `Error` for a failure that a caller can act on, and write `Error(new X(...))` in the `return` itself: Foam reads the return paths to learn which errors the step has. Throw an exception for a fault that no caller handles. Write every step with `[Step]`: a class that implements `IStep<T>` by hand, and the plan model behind `Plan`, are experimental, see [runtime plans](../runtime-plans.md).

## Name things

| Thing                                          | Rule                                                                                                                                                                      | Good                                   | Bad                                           |
| ---------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | -------------------------------------- | --------------------------------------------- |
| Use case                                       | A verb and the entity, in the caller’s words                                                                                                                              | `RenameProject`                        | `HandleRename`                                |
| Change                                         | The verb of the model method, under the entity’s `Write` group                                                                                                            | `Projects.Write.Rename`                | `RenameLoadedProject`                         |
| Lookup                                         | `<Group>.GetBy<Key>` returns the value or its own error. `Find` may return `null`. Keep conditions out of the name.                                                       | `Projects.GetById`                     | `GetWritableProject`                          |
| Check: a composition that ensures a condition  | `Can<Verb>`, returns `IStep<Unit>`, marks its input `[Ensures<...>]`                                                                                                      | `Projects.CanWrite`                    | `WritePermissionCheck`                        |
| Input check                                    | `Check<Condition>`, returns an error without proving a condition                                                                                                          | `Projects.CheckName`                   | `ValidateName`                                |
| Fact: the empty class that names the condition | An adjective                                                                                                                                                              | `Writable`, `Tracked`                  | `CanWriteMarker`                              |
| Error                                          | One plain record per reason, at least as visible as the steps that return it ([FOAM222](../diagnostics/foam222.md))                                                       | `ProjectNotFound`, `AccessDenied`      | `ProjectNotFoundError`, `Rejected("missing")` |
| Wrapper: a step that runs a step it receives   | What it adds, with the child first as `IStep<T> Next`                                                                                                                     | `Transaction<T>`, `CountCalls<T>`      | `StepRunner<T>`                               |
| Input or member of a step                      | Not a name that Foam generates: `Plan`, `Result`, `RunAsync`, and `Error` on a step that can fail or a wrapper that is not generic ([FOAM107](../diagnostics/foam107.md)) | `Reason`                               | `Error`, `Result`                             |

## Cut steps for reuse

Start a file with the use case. Use a private method for a calculation or part of the plan. For a lookup that needs a service and has only this caller, nest a private `[Step]` inside the operation and use `new`. Put shared steps in the entity group, in their own files in the entity folder. Put common work like saving a unit of work in a shared folder. Here `Rename` writes immediately. With EF Core, change the model first and save once after the changes.

**Keep the lookup and the check as two steps, and combine them where the write happens.** Every reader can then share the lookup, and the check stays visible next to the write that it protects.

```csharp
// RenameProject.cs
namespace ProjectTracker;
public static partial class Projects
{
    [Step]
    public sealed partial record CanWrite([Ensures<Writable>] Project Project)
    {
        private static bool IsWritable([Proves<Writable>] Project project) => project.IsWritable;

        private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new AccessDenied(Project.Id));
    }
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Rename([Requires<Writable>] Project Project, string Name)
        {
            private Task<Project> Execute(ProjectStore store, CancellationToken cancellationToken)
                => store.SaveAsync(Project with { Name = Name }, cancellationToken);
        }
    }
}
[Step]
public sealed partial record RenameProject(int Id, string Name)
{
    private IStep<Project> Execute()
        => from project in Projects.GetById(Id)
           where Projects.CanWrite(project)
           select Projects.Write.Rename(project, Name);
}
```

- **Pass the checked value to the write.** `Projects.Write.Rename(Project, Name)` works after any lookup. `Projects.Write.RenameById(Id, Name)` would hide a second lookup. `[Requires<Writable>]` requires the check on that same project. Foam trusts a `true` answer from `IsWritable` (`Proves`) and verifies that `Projects.CanWrite` succeeds only on that answer (`Ensures`). See [conditions](conditions.md).
- **Put behaviour around a step in a wrapper.** Write a transaction or an audit entry once, then use it as `Transaction(work)`. See [wrappers](wrappers.md). To time, log or trace steps, change no call and add a listener, see [observing](observing.md).
- **Reuse a composition when you need its whole plan**, such as the check and its error in `Projects.CanWrite`. Otherwise, call the individual steps.

## Compose

Keep `where` for checks. Use `from _ in Projects.NotifyOwner(project)` for an action whose result you do not need. Because `_` is a range variable and can be declared only once in a query, chain two actions in one clause: `from _ in Calls.LogStart("Notify").Then(Projects.NotifyOwner(project))`.

Use a query when later steps need earlier values, and methods when one value flows through. The first error ends the plan and becomes its result. Use a [private method](composition.md#private-methods) on the operation for a calculation that can fail (`Result<T>`) or a part of the plan (`IStep<T>`). Put calls to other systems in a leaf. A branch on a value, items or steps that overlap, all errors of a form at once and recursion are on the [composition](composition.md) page.

| To                                                      | Query                                                                                                | Method                                     |
| ------------------------------------------------------- | ---------------------------------------------------------------------------------------------------- | ------------------------------------------ |
| Run the next step with the value so far                 | `from y in Projects.GetById(x)`, or `select Projects.GetById(x)` to run it last and return its value | `.Then(x => Projects.GetById(x))`          |
| Run a check and keep the value                          | `where Projects.CanWrite(x)`                                                                         | `.Do(x => Projects.CanWrite(x))`           |
| Compute a value                                         | `let name = x.Name`, `select x.Name`                                                                 | `.Map(x => x.Name)`                        |
| Run a step for each item and collect the values         | `from all in ForEach(ids, id => Projects.GetById(id))`                                               | `ForEach(ids, id => Projects.GetById(id))` |
| Handle or replace an error, see [recovery](recovery.md) | On the step inside a clause                                                                          | `.OrElse(...)`, `.MapError(...)`           |

## Run a step

To inject `IStepExecutor`, register it once with `services.AddFoam()`. Put that call last in a registration chain because it returns the Foam builder. Await `ExecuteAsync` to run a step yourself. A [Minimal API handler](endpoints.md) can return the step instead. Inside a composition, let the plan run the step.

```csharp
// Program.cs
using Microsoft.Extensions.DependencyInjection;
using ProjectTracker;

var services = new ServiceCollection();
services.AddSingleton<ProjectStore>().AddFoam();
await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var executor = scope.ServiceProvider.GetRequiredService<IStepExecutor>();
foreach (var id in new[] { 1, 2 })
{
    Console.WriteLine(await executor.ExecuteAsync(new RenameProject(id, "Launch"), CancellationToken.None) switch
    {
        Project project => $"Renamed to {project.Name}",
        ProjectNotFound missing => $"Project {missing.Id} is missing",
        AccessDenied denied => $"Project {denied.Id} is read-only"
    });
}
```

```text
Renamed to Launch
Project 2 is read-only
```

**Switch over the cases of the result: the value type and each error.** The compiler then reports a case that you miss, and an arm for an error that the step no longer has. A chain that is built outside of a step, for example with `.Map(...)`, returns the plain `Result<T>` with `IsOk`, `Value` and `Error`. See [running](running.md) for the other members, cancellation, the executor's scope and the check of registrations at startup.

## Follow these rules everywhere

1. **Only an executor or a plan runs a step.** Keep `Execute` private and never call it. Inside a composition, never await, run or send anything.
2. **Pass a lambda, not a grouped method name:** `.Then(id => Projects.GetById(id))`. See [composition](composition.md#call-a-grouped-step).
3. **A check covers the name it received.** A changed value needs a new name and its own check. See [conditions](conditions.md).
4. **Fix the first FOAM diagnostic first.** Its message names the step, what Foam found, and the edit to make. Its page, such as `diagnostics/foam401.md`, is in the installed docs, which match your compiler: [diagnostics](diagnostics.md) says where they are and lists the frequent fixes. Done means the diagnostic is gone, the check or error that it protects is still in the plan, and a test covers it.

## Open the page for your task

- [Refactoring](refactoring.md): move existing controllers, endpoints, resolvers, handlers or services to steps.
- [Composition](composition.md): a branch on a value, a loop over items, steps that overlap, all errors of a form at once, recursion or a grouped call in a lambda.
- [Conditions](conditions.md): a lookup or write that needs a check, or a FOAM4xx diagnostic.
- [Recovery](recovery.md): a fallback, a translated error, a retry or a deadline, or a FOAM3xx diagnostic.
- [Resources](resources.md): a transaction, a connection or another scoped resource, nested scopes, or a FOAM5xx diagnostic.
- [Wrappers](wrappers.md): behaviour around a step that you write once, a generic step, or steps in a shared project.
- [Running](running.md): registration, the parameters of `Execute`, cancellation, reading a result, or a FOAM9xx exception.
- [Testing](testing.md): a test of a leaf or a use case, or replacing a step in a test.
- [Observing](observing.md): timing, logging or tracing steps.
- [Diagnostics](diagnostics.md): a FOAM id, or a build error in a step that you do not understand.
- Run a step from a [Minimal API endpoint](endpoints.md) or a [Hot Chocolate resolver](hotchocolate.md).
- [Mocha](mocha.md): send a step as a message.
- [Docs index](../llms.txt): find a guide when none of these pages covers the task.
