# Run a step and read its result

Read [SKILL.md](SKILL.md) first. This page adds files to its `ProjectTracker` project. For depth, see the guide on [running work](../running-steps.md).

To run a step yourself, use `await executor.ExecuteAsync(step, cancellationToken)`. It returns a `ValueTask`, also for a step in which nothing waits. A step has no method that you call yourself.

## Get an executor

| Where the code runs                                           | Write                                                                                                   |
| ------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------- |
| A class that the container creates for a request or a message | Inject `IStepExecutor`. It is a scoped service and gives each leaf the services of its scope.           |
| A singleton, such as a background service                     | Create a scope for each piece of work and resolve `IStepExecutor` from it, as `RenameWorker` does below |
| A test or a script                                            | `new StepExecutor()`, or `new StepExecutor(services)` when a leaf needs a service                       |

`services.AddFoam()` registers the scoped `IStepExecutor` and the singleton `StepRuntime` behind it. It returns the Foam builder, which takes `ValidateOnStart()` and the [listeners](observing.md).

```csharp
// Registration.cs
using Microsoft.Extensions.DependencyInjection;

namespace ProjectTracker;

public static class ProjectRegistration
{
    public static void AddProjects(this IServiceCollection services)
    {
        services.AddSingleton<ProjectStore>().AddSingleton<RenameWorker>();
        services.AddFoam().ValidateOnStart();
    }
}

public sealed class RenameWorker(IServiceScopeFactory scopes)
{
    public async Task<bool> RenameAsync(int id, string name, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var executor = scope.ServiceProvider.GetRequiredService<IStepExecutor>();
        var result = await executor.ExecuteAsync(new RenameProject(id, name), cancellationToken);
        return result.IsOk;
    }
}
```

## Give a leaf what it needs

| Parameter of `Execute`     | Comes from                                                                                                                    |
| -------------------------- | ----------------------------------------------------------------------------------------------------------------------------- |
| `CancellationToken`        | The token that was passed to `ExecuteAsync`. An enclosing `Timeout` cancels it earlier.                                       |
| `[Scoped] Session session` | The nearest surrounding `Provide` of that type, see [resources](resources.md). As `Session?` it is `null` when there is none. |
| `StepContext context`      | The run itself: `context.Services`, `context.CancellationToken`, and `context.InvokeAsync(step)`                              |
| Any other type             | The service provider of the executor. The service is required, also when the parameter is nullable.                           |

A service that is not registered throws an `InvalidOperationException` with the code [FOAM904](../diagnostics/foam904.md) when the first leaf that needs it runs. Two checks find it earlier, and neither resolves a service:

- **`ValidateOnStart()`** fails the start of a .NET host (`Host` or `WebApplication`) with [FOAM928](../diagnostics/foam928.md), which names every missing service and the steps that need it. It checks every step of the host project and of the projects it references, also a step that this host never runs, and the package steps that their compositions call. Call it only in a host that registers the services of all those steps.
- **`Plan.Validate(provider).ThrowIfInvalid()`** checks one use case, with or without a host, and throws [FOAM922](../diagnostics/foam922.md), as the program below shows. Do not read `MissingServices` alone. A call that Foam could not check, such as a leaf that takes a `StepContext`, is in `UncheckedSteps`, also when its services are registered. `ThrowIfInvalid()` throws for either list. For an unchecked call, run the use case in a test.

**Compose steps in a composition, not in a leaf.** A leaf can run a step with `context.InvokeAsync(step)` when only run-time data decides which step that is. Foam then checks nothing about that step: not its errors and not its conditions. `Projects.Exists` shows the form:

```csharp
// ProjectExists.cs
namespace ProjectTracker;

public static partial class Projects
{
    [Step]
    public readonly partial record struct Exists(int Id)
    {
        private async Task<bool> Execute(StepContext context) => (await context.InvokeAsync(Projects.GetById(Id))).IsOk;
    }
}
```

## Cancel a run

- **Pass the caller's token to `ExecuteAsync`.** Foam checks it before each step starts and hands it to every leaf that asks for a `CancellationToken`. Cancellation can stop a run between a save and a notification. Preserve any deliberate use of `CancellationToken.None` when moving existing code.
- **Pass the leaf's token on** to the asynchronous calls that the leaf makes. A leaf that ignores it runs to its end.
- **A canceled run throws `OperationCanceledException`** from `ExecuteAsync`. It is not an error of the step, so `OrElse`, `MapError` and `Retry` do not see it, and no arm of a result `switch` handles it.
- **Cleanup still runs.** The release of `Using` and the step of `Finally` get a token that cannot be canceled.

An exception that a leaf throws leaves `ExecuteAsync` in the same way.

## Read the result

A named `[Step]` other than a generic wrapper returns its own result type, such as `RenameProject.Result`. Its cases are the value type and each error that the step can return, so a `switch` over it is complete when it names them all:

| The result                                                                                                                                                        | Arms of the `switch`                                        |
| ----------------------------------------------------------------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------- |
| A value and errors                                                                                                                                                | `Project project => ...`, and one arm for each error type   |
| A nullable value                                                                                                                                                  | The same, and `null => ...`                                 |
| No value (`IStep<Unit>`)                                                                                                                                          | `Unit => ...`, and one arm for each error type              |
| A step whose errors Foam cannot list, such as one that calls a hand-written step, or a [wrapper](wrappers.md) that is not generic and does not handle every error | The same, and `Failure failure => ...` for the unknown ones |

When an error is added to a step, the build reports CS8509 at every `switch` that has no arm for it. When an error is gone, for example because a check was removed, the build reports CS8121 at the arm that names it:

```csharp
// Wrong.cs
namespace ProjectTracker;

public static class Describe
{
    // Wrong: CS8509. RenameProject can also fail with AccessDenied.
    public static string Rename(RenameProject.Result result) => result switch
    {
        Project project => project.Name,
        ProjectNotFound => "missing"
    };

    // Wrong: CS8121. Projects.GetById cannot fail with AccessDenied.
    public static string Lookup(Projects.GetById.Result result) => result switch
    {
        Project project => project.Name,
        ProjectNotFound => "missing",
        AccessDenied => "denied"
    };
}
```

For a single question, use the members:

| Member                                                     | Meaning                                                                                                                                                                 |
| ---------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `IsOk`                                                     | `true` when the step succeeded                                                                                                                                          |
| `Value`                                                    | The value. It throws an `InvalidOperationException` on a failed result.                                                                                                 |
| `Error`                                                    | The error. On the result of a named step it is the step's `Error` type, which holds one of the declared errors: match it with `is` or `switch`. It is empty on success. |
| `TryGetValue(out var value)`, `TryGetError(out var error)` | `true` and the value, or `true` and the error. Only on the result of a named step.                                                                                      |

Two shapes fail at run time. `result is { Value: var project }` compiles without a warning and throws on a failed result, so check `IsOk` first. A `switch` with only `{ Error: ... }` arms throws on a success. The compiler reports that in some places only, as the warning CS8655, so do not wait for it: add an arm for the value.

**A chain outside of a step, an `IStep<T>` variable and a generic wrapper return the plain `Result<T>`.** It has `IsOk`, `Value` and `Error` only. `Value` and `Error` each throw when read on the other outcome, and `Error` is an untyped `Failure`: `Error.Value` is the error as an `object`, and `Error.Type` is its type. To get the typed cases, call the chain or the wrapper inside a composition and run that.

```csharp
// Program.cs
using Microsoft.Extensions.DependencyInjection;
using ProjectTracker;

var services = new ServiceCollection();
services.AddProjects();
await using var provider = services.BuildServiceProvider();
Console.WriteLine($"Renamed: {await provider.GetRequiredService<RenameWorker>().RenameAsync(1, "Launch", CancellationToken.None)}");

var executor = new StepExecutor(provider);
var renamed = await executor.ExecuteAsync(new RenameProject(2, "Launch"));
Console.WriteLine(renamed.TryGetError(out var error) && error is AccessDenied denied ? $"Typed error: {denied}" : "No error");

var exists = await executor.ExecuteAsync(Projects.Exists(3));
Result<Project> chain = await executor.ExecuteAsync(Projects.GetById(3).Do(project => Projects.CanWrite(project)));
Console.WriteLine($"Exists: {exists.Value}. Plain error: {chain.Error.Type.Name} with {chain.Error.Value}");

using var canceled = new CancellationTokenSource();
canceled.Cancel();
try
{
    await executor.ExecuteAsync(new RenameProject(1, "Draft"), canceled.Token);
}
catch (OperationCanceledException)
{
    Console.WriteLine($"Canceled. The name is still {(await executor.ExecuteAsync(Projects.GetById(1))).Value.Name}");
}

try
{
    await new StepExecutor().ExecuteAsync(Projects.GetById(1));
}
catch (InvalidOperationException missing)
{
    Console.WriteLine($"Thrown: {missing.Data["foam.code"]}");
}

RenameProject.Plan.Validate(provider).ThrowIfInvalid();
await using var empty = new ServiceCollection().BuildServiceProvider();
try
{
    RenameProject.Plan.Validate(empty).ThrowIfInvalid();
}
catch (InvalidOperationException invalid)
{
    Console.WriteLine($"Invalid: {invalid.Data["foam.code"]}, {invalid.Message.Split(" is registered")[0]}");
}
```

```text
Renamed: True
Typed error: AccessDenied { Id = 2 }
Exists: False. Plain error: ProjectNotFound with ProjectNotFound { Id = 3 }
Canceled. The name is still Launch
Thrown: FOAM904
Invalid: FOAM922, [FOAM922] Cannot verify the plan's service registrations. No service of type 'ProjectTracker.ProjectStore'
```

## Use the rest when you need it

- **Several kinds of success.** When a caller must tell two successful outcomes apart, such as `Assigned` and `AlreadyAssigned`, the leaf declares a union of them as its value. See [Keep multiple successful outcomes together](../writing-steps.md#return-several-kinds-of-success).
- **Runtime async.** Foam works with the default compiler settings. The guide on [running steps](../running-steps.md#runtime-async) names the project property that makes generated code faster.
- **[Minimal API endpoints](endpoints.md).** Return a step from a handler with `Foam.AspNetCore`. Use `MapError` to choose the HTTP response for each expected error.
- **[Hot Chocolate](hotchocolate.md).** Run a step from a GraphQL resolver with or without generator support.
- **Mocha.** If the application sends messages through Mocha's `ISender`, a step can be the message, see [Mocha](mocha.md).
