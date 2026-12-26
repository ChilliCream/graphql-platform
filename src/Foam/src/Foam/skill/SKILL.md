---
name: foam
description: Use when writing, naming, splitting, composing, running, testing or observing Foam steps in C#, scoping a resource or a transaction, or fixing a FOAM diagnostic. Signs of Foam in a codebase are `[Step]` records, `IStep<T>`, `using static <Namespace>.Steps;`, `StepExecutor`, `IStepExecutor` and diagnostic ids that start with FOAM.
---

# Foam

Foam cuts a use case into **steps**. A step is a record marked `[Step]` that describes one operation. The build generates the rest of the record and checks how the steps fit together: which errors a caller has to handle, and which check has to run before a write. There are two kinds:

- A **leaf** does the work. Its `Execute` method is ordinary C# and returns a value or an error.
- A **composition** combines steps. Its `Execute` method returns one expression of type `IStep<T>`. That expression is the **plan**: Foam checks it at build time and follows it when the step runs.

For every step, Foam generates a **factory** method with the record's name, on a class called `Steps` in the record's namespace. `GetProjectById(1)` creates the step and runs nothing. The step runs when a composition calls it or when you pass it to an executor.

This page is enough to write, compose and run a use case. For everything else, the [last section](#open-the-page-for-your-task) names the page to open. The code blocks on this page form one project, and most other pages add files to it. It targets `net11.0` with implicit usings and references the packages `Foam` and `Microsoft.Extensions.DependencyInjection`. `Foam.Flow` holds `Ok`, `Error` and the operations that are called by name, such as `ForEach`. Add one `global using static <Namespace>.Steps;` for each namespace that declares steps.

```csharp
// Model.cs
global using Foam;
global using static Foam.Flow;
global using static Projects.Steps;

namespace Projects;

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

- **Make an operation a step when the caller should see it in the plan:** it can fail in named ways, it needs a checked condition or a scoped resource, or several use cases share it. `GetProjectById` below can fail, and every use case starts with it.
- **A leaf does one piece of I/O or makes one decision.** The code inside it stays plain C#, including statements, loops and conditions.
- **A calculation that cannot fail is not a step.** Write it as a method, or inside a composition as `.Map(project => project.Name.Trim())`.
- **A composition is one use case, named for what the user wants**, such as `RenameProject`. Its `Execute` takes no parameters and is one expression, so every step call in it is visible to the build.

## Write a leaf

```csharp
// GetProjectById.cs
namespace Projects;

[Step]
public readonly partial record struct GetProjectById(int Id)
{
    private Result<Project> Execute(ProjectStore store)
        => store.Find(Id) is { } project ? Ok(project) : Error(new ProjectNotFound(Id));
}
```

A step is a top-level positional record with exactly one `Execute` method, and that method is private, because only Foam calls it. Keep the generated constructor and properties, and put input handling in `Execute`. Declare a leaf as `readonly partial record struct` or `sealed partial record`. Declare a composition as `sealed partial record`, because a lambda in a struct cannot read the struct's inputs.

A value that the caller chooses is a positional parameter of the record. A service or the `CancellationToken` is a parameter of `Execute` on the leaf that uses it, see [running](running.md). A resource that a surrounding step opened, such as a transaction, is a `[Scoped]` parameter of `Execute`, see [resources](resources.md).

| The leaf | `Execute` returns |
|---|---|
| Can fail | `Result<T>`, as `Ok(value)` or `Error(error)`. With no value, `Result<Unit>` and `Ok()`: `Unit` is the type of "no value". |
| Cannot fail | `T`, or `void` |
| Waits for I/O | A `Task` or `ValueTask` of the same type, such as `Task<Result<T>>`, or a plain `Task` |

Use `Error` for a failure that a caller can act on, and write `Error(new X(...))` in the `return` itself: Foam reads the return paths to learn which errors the step has. Throw an exception for a fault that no caller handles. Write every step with `[Step]`: a class that implements `IStep<T>` by hand, and the plan model behind `Plan`, are experimental, see [runtime plans](../runtime-plans.md).

## Name things

| Thing | Rule | Good | Bad |
|---|---|---|---|
| Step | A verb phrase, because the factory call reads as a statement | `SaveProduct`, `RenameProject` | `ProductSaver`, `RenameStep` |
| Lookup | `Get<Entity>By<Key>`, with no condition in the name, so that readers and writers share it | `GetProjectById` | `GetWritableProject` |
| Check: a leaf that proves a condition | `Can<Verb>`, returns `Result<Unit>`, marks its input `[Proves<...>]` | `CanWrite` | `WritePermissionCheck` |
| Fact: the empty class that names the condition | An adjective | `Writable`, `Tracked` | `CanWriteMarker` |
| Error | What happened, as a plain record that is at least as visible as the steps that return it ([FOAM222](../diagnostics/foam222.md)) | `ProjectNotFound`, `AccessDenied` | `ProjectNotFoundError`, `AccessException` |
| Wrapper: a step that runs a step it receives | What it adds, with the child first as `IStep<T> Next` | `Transaction<T>`, `CountCalls<T>` | `StepRunner<T>` |
| Input or member of a step | Not a name that Foam generates: `Plan`, `Result`, `RunAsync`, and `Error` on a step that can fail or a wrapper that is not generic ([FOAM107](../diagnostics/foam107.md)) | `Reason` | `Error`, `Result` |

## Cut steps for reuse

**Keep the lookup and the check as two steps, and combine them where the write happens.** Every reader can then share the lookup, and the check stays visible next to the write that it protects.

```csharp
// RenameProject.cs
namespace Projects;

[Step]
public readonly partial record struct CanWrite([Proves<Writable>] Project Project)
{
    private Result<Unit> Execute() => Project.IsWritable ? Ok() : Error(new AccessDenied(Project.Id));
}

[Step]
public readonly partial record struct Rename([Requires<Writable>] Project Project, string Name)
{
    private Task<Project> Execute(ProjectStore store, CancellationToken cancellationToken)
        => store.SaveAsync(Project with { Name = Name }, cancellationToken);
}

// Prefer: the use case shows the lookup, the check and the write.
[Step]
public sealed partial record RenameProject(int Id, string Name)
{
    private IStep<Project> Execute()
        => from project in GetProjectById(Id)
           where CanWrite(project)
           from renamed in Rename(project, Name)
           select renamed;
}

// Avoid: this adds one more step for each combination of a lookup and a condition.
[Step]
public sealed partial record GetWritableProject(int Id)
{
    private IStep<Project> Execute() => GetProjectById(Id).Do(project => CanWrite(project));
}
```

- **Pass a leaf the value it works on.** `Rename(Project, Name)` works after any lookup. `RenameById(Id, Name)` would hide a second lookup.
- **A write declares what it needs and leaves the check to the use case.** `[Proves<Writable>]` says that a successful `CanWrite` proves its input is writable. `[Requires<Writable>]` makes the build fail when `Rename` gets a project without that proof. A composition that guarantees a condition declares `[Ensures<Writable>]`, and the build verifies it. See [conditions](conditions.md).
- **Put behaviour around a step in a wrapper.** Write a transaction or an audit entry once, then use it as `Transaction(work)`. See [wrappers](wrappers.md). To time, log or trace steps, change no call and add a listener, see [observing](observing.md).
- **Call a composition from another one only to run its whole use case.** To reuse a part of it, call its leaves.

## Compose

Use a query when later steps need earlier values, and methods when one value flows through. The first error ends the plan and becomes its result. Write each step call directly in the expression, and put statements and calls to other systems in a leaf. A branch on a value, items or steps that overlap, all errors of a form at once and recursion are on the [composition](composition.md) page.

| To | Query | Method |
|---|---|---|
| Run the next step with the value so far | `from y in Next(x)` | `.Then(x => Next(x))` |
| Run a check and keep the value | `where CanWrite(x)` | `.Do(x => CanWrite(x))` |
| Compute a value | `let name = x.Name`, `select x.Name` | `.Map(x => x.Name)` |
| Run a step for each item and collect the values | `from all in ForEach(ids, id => GetProjectById(id))` | `ForEach(ids, id => GetProjectById(id))` |
| Handle or replace an error, see [recovery](recovery.md) | On the step inside a clause | `.OrElse(...)`, `.MapError(...)` |

## Run a step

Register Foam once with `services.AddFoam()`. The call returns the Foam builder, not the service collection, so put it last in a registration chain. Inject `IStepExecutor` where work starts, such as an endpoint or a message handler, and await `ExecuteAsync`, which is the one way to run a step. Inside a composition, call the factory and let the plan run the step.

```csharp
// Program.cs
using Microsoft.Extensions.DependencyInjection;
using Projects;

var services = new ServiceCollection();
services.AddSingleton<ProjectStore>().AddScoped<ProjectService>().AddFoam();
await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var projects = scope.ServiceProvider.GetRequiredService<ProjectService>();
Console.WriteLine(await projects.RenameAsync(1, "Launch", CancellationToken.None));
Console.WriteLine(await projects.RenameAsync(2, "Launch", CancellationToken.None));
// In a script or a test, create the executor. `new StepExecutor()` is enough when no leaf needs a service.
var executor = new StepExecutor(scope.ServiceProvider);
var name = await executor.ExecuteAsync(GetProjectById(3).Map(project => project.Name));
Console.WriteLine(name.IsOk ? name.Value : $"Failed: {name.Error.Value}");

public sealed class ProjectService(IStepExecutor executor)
{
    public async Task<string> RenameAsync(int id, string name, CancellationToken cancellationToken)
        => await executor.ExecuteAsync(RenameProject(id, name), cancellationToken) switch
        {
            Project project => $"Renamed to {project.Name}",
            ProjectNotFound missing => $"Project {missing.Id} is missing",
            AccessDenied denied => $"Project {denied.Id} is read-only"
        };
}
```

```text
Renamed to Launch
Project 2 is read-only
Failed: ProjectNotFound { Id = 3 }
```

**Switch over the cases of the result: the value type and each error.** The compiler then reports a case that you miss, and an arm for an error that the step no longer has. A chain that is built outside of a step, such as `name` above, returns the plain `Result<T>` with `IsOk`, `Value` and `Error`. See [running](running.md) for the other members, cancellation, the executor's scope and the check of registrations at startup.

## Follow these rules everywhere

1. **Only an executor or a plan runs a step.** Keep `Execute` private and never call it. Inside a composition, never await, run or send anything: call the factory.
2. **Steps in different namespaces can share a name.** C# picks one by the arguments. If two fit equally, qualify the call: `Projects.Steps.GetProjectById(id)`. See [composition](composition.md#use-one-step-name-in-several-namespaces).
3. **A check covers the name it received.** A changed value needs a new name and its own check. See [conditions](conditions.md).
4. **Fix the first FOAM diagnostic first.** Its message names the step, what Foam found, and the edit to make. Its page, such as `diagnostics/foam401.md`, is in the installed docs, which match your compiler: [diagnostics](diagnostics.md) says where they are and lists the frequent fixes. Done means the diagnostic is gone, the check or error that it protects is still in the plan, and a test covers it.

## Open the page for your task

- [Composition](composition.md): a branch on a value, a loop over items, steps that overlap, all errors of a form at once, or recursion.
- [Conditions](conditions.md): a write that needs a check, or a FOAM4xx diagnostic.
- [Recovery](recovery.md): a fallback, a translated error, a retry or a deadline, or a FOAM3xx diagnostic.
- [Resources](resources.md): a transaction, a connection or another scoped resource, nested scopes, or a FOAM5xx diagnostic.
- [Wrappers](wrappers.md): behaviour around a step that you write once, a generic step, or steps in a shared project.
- [Running](running.md): registration, the parameters of `Execute`, cancellation, reading a result, or a FOAM9xx exception.
- [Testing](testing.md): a test of a leaf or a use case, or replacing a step in a test.
- [Observing](observing.md): timing, logging or tracing steps.
- [Diagnostics](diagnostics.md): a FOAM id, or a build error in a step that you do not understand.
- [Hot Chocolate](hotchocolate.md): return a step from a GraphQL resolver.
- [Mocha](mocha.md): send a step as a message. The [docs index](../llms.txt) lists the guides for people.
