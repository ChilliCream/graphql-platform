---
title: "Running Steps"
description: "Run a Foam operation from your application, handle its result, cancel it, and check at startup that its services are registered."
---

An executor runs a step, gives it the services it needs, and returns its result.

The example on this page is `RenameProject`, an operation that loads a project by its ID, checks that the project may be edited, and saves its new name.

Calling `new RenameProject(1, "Launch")` only creates the step. Nothing is loaded or saved until an executor runs it.

# Register Foam

Call `AddFoam` on your application's service collection to make the executor available to your classes through dependency injection. In an ASP.NET Core application, this is `builder.Services`.

```csharp
services.AddFoam();
```

You still need to register the services that your steps use, such as a store class or a `DbContext`, in the same way as any other service in your application. The steps themselves do not need to be registered.

# Run a step

Inject `IStepExecutor` into your application class and pass the whole operation to `ExecuteAsync`. The result holds either the renamed `Project` or one of the expected errors of the operation. An expected error is not thrown, so your code has to look at the result to know whether the operation failed.

In this example, `ProjectService` runs `RenameProject` and uses a switch expression to turn each outcome into a message. The `ct` parameter is the caller's cancellation token.

```csharp
public sealed class ProjectService(IStepExecutor executor)
{
    public async Task<string> RenameAsync(
        int id, string name, CancellationToken ct)
        => await executor.ExecuteAsync(new RenameProject(id, name), ct) switch
        {
            Project project => $"Renamed to {project.Name}",
            AccessDenied denied => $"Cannot edit {denied.Id}",
            ProjectNotFound missing => $"Cannot find {missing.Id}"
        };
}
```

Foam collects the expected errors of the operation at build time, so the switch does not need a default case. If you add a step that can return another expected error, the compiler warns you that the switch is missing a case. If the value of the operation can be `null`, as in `IStep<Project?>`, the switch also needs an arm for `null`, which is a success and not an error.

Run the whole operation when a step requires a condition. `Projects.Write.Rename` requires a project that `Projects.CanWrite` has checked, so passing `Projects.Write.Rename` directly to the executor is a build error, [FOAM410](./diagnostics/foam410.md). See [Conditions](./conditions/index.md) for how Foam verifies the check.

# Separate success from failure

`TryGetValue` tells you whether the operation succeeded and gives you the value if it did. This is useful when most of your code deals with the success case. When `TryGetValue` returns `false`, the `Error` property holds the expected error, so a switch on it only needs to cover the error cases.

This example prints the new project name on success and a message for the specific error otherwise:

```csharp
var result = await executor.ExecuteAsync(
    new RenameProject(id, "Launch"), ct);

if (result.TryGetValue(out var project))
{
    Console.WriteLine($"Renamed to {project.Name}");
}
else
{
    Console.WriteLine(result.Error switch
    {
        AccessDenied denied => $"Cannot edit {denied.Id}",
        ProjectNotFound missing => $"Cannot find {missing.Id}"
    });
}
```

If you only need to know whether the operation succeeded, use `IsOk`. You can read the `Value` property directly when you already know that the operation succeeded, for example after checking `IsOk`. Reading `Value` on a failed result throws an `InvalidOperationException`.

You can also use `TryGetError` to get the expected error if there is one. When a step has no expected errors, Foam generates a result type that has neither `Error` nor `TryGetError`.

Prefer the `switch` over the cases, because the compiler checks it. Two patterns build without a warning and can throw at run time. The pattern `result is { Value: var project }` reads `Value` even when the step failed. A `switch` that has only arms such as `{ Error: ProjectNotFound }` has no arm for a success.

## Results without a list of errors

Foam generates a result type for each step you declare. A chain that you build outside of a step has none, and neither does a [generic wrapper](./wrapping-steps.md) that you pass to the executor yourself. For these, `ExecuteAsync` returns a plain `Result<T>`:

```csharp
Result<Project> result = await executor.ExecuteAsync(
    Projects.GetById(id).Do(project => Projects.CanWrite(project)), ct);
```

Its `Error` is a `Failure` that holds the `Type` and the `Value` of the error, so the compiler cannot tell you which errors are possible. Reading `Error` after a success throws an exception. Put the chain into an operation if you want a case for each error.

Sometimes Foam cannot list every error of a step, for example when the step calls one that you wrote without `[Step]`. Its result then has the additional case `Failure`. So does the result of a [wrapper](./wrapping-steps.md) that is not generic, because it also returns the errors of the step you pass to it.

# Cancel a run

Pass a `CancellationToken` as the second argument to `ExecuteAsync` so that the run can stop when nobody needs its result. In an ASP.NET Core web request, the framework provides a token and cancels it when the client disconnects.

Foam [passes the token to the steps](./writing-steps.md#pass-on-the-cancellation-token), but a running step stops early only if it uses the token. After cancellation, Foam does not start the next step, but still runs [cleanup](./resources/index.md).

A canceled run normally ends with an `OperationCanceledException` rather than an expected error. If the last step is already running and ignores the token, you can still receive its result. Cancellation does not undo work that earlier steps have already done, such as saving a change to the database.

# Unexpected exceptions

When a step throws an exception, for example because the database connection is lost, `ExecuteAsync` throws the same exception to its caller. Foam does not turn the exception into a result, so it never appears as a case in the `switch`.

Foam still runs cleanup before the caller receives the exception. If cleanup also throws, the caller receives a `CleanupException` containing both exceptions.

Handle these exceptions where your application already handles them, for example in the error middleware of ASP.NET Core (see [When a step throws](./errors/index.md#when-a-step-throws)).

# Services and scopes

All steps in a run get their services from the same scope as the executor, which is a scoped service. In a web request, this means the steps share the scoped services of that request, such as an Entity Framework Core `DbContext`.

This also applies to steps that run at the same time with [`WhenAll`](./composition/when-all.md) or [`ParallelForEach`](./composition/when-all.md#parallelforeach). By default, these steps get the same `DbContext`, but a `DbContext` can only perform one operation at a time. See [Scoped services in overlapping steps](./composition/when-all.md#scoped-services-in-overlapping-steps).

Register a class that takes the executor in its constructor, such as `ProjectService`, as scoped or transient. A singleton, such as a background service, lives longer than any individual scope, so it cannot take the executor in its constructor. Instead, it must create a scope and get the executor from it, as the background service `RenameWorker` does here to run the rename operation:

```csharp
public sealed class RenameWorker(IServiceScopeFactory scopeFactory)
    : BackgroundService
{
    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var executor = scope.ServiceProvider
            .GetRequiredService<IStepExecutor>();

        var result = await executor.ExecuteAsync(
            new RenameProject(1, "Launch"), stoppingToken);

        Console.WriteLine(result.IsOk ? "Renamed" : "Not renamed");
    }
}
```

# Check services at startup

`ValidateOnStart` checks at startup that the services your steps need are registered. Without this check, you only notice a missing registration when a step that needs the service runs and throws an exception. Enable the check when registering Foam:

```csharp
services.AddFoam().ValidateOnStart();
```

In an application with a .NET host, such as an ASP.NET Core application, a missing registration prevents the application from starting. Here, the step `Projects.Fetch` needs the service `ProjectApi`, which is not registered:

```text wrap
[FOAM928] Services needed by the application's steps are not registered. No service of type 'ProjectTracker.ProjectApi' is registered for 'ProjectTracker.Projects.Fetch' at Projects.cs(10,21).
```

To run the check only during development, call `ValidateOnStart` on the value that `AddFoam` returns. Here, `builder` is the host builder of your application:

```csharp
var foam = builder.Services.AddFoam();
if (builder.Environment.IsDevelopment())
{
    foam.ValidateOnStart();
}
```

The check covers all steps Foam finds in your project and its referenced projects, even those your application never runs. Only enable it if your application registers the services for all those steps. If two applications share a project with steps, call `ValidateOnStart` in the applications, not in the shared project.

The check also covers the steps from packages that your operations call. It does not cover every service. For example, Foam does not know which services a step gets through a `StepContext` parameter (see [FOAM928](./diagnostics/foam928.md) for the exact rules). If such a service is missing, you only find out when the step runs.

The check looks only at service registrations and does not create the services, so a registered service can still fail when it is created.

# Run a step in a script or a test

In a script or a test, you can create a `StepExecutor` yourself without calling `AddFoam`. The steps get their services from the service provider you pass to the executor.

For `RenameProject`, the only service is `ProjectStore`, which stores projects in memory. The following example uses the `Microsoft.Extensions.DependencyInjection` package to set up the services needed to rename a writable project in the store.

```csharp
var store = new ProjectStore();
store.Save(new Project(1, "Draft", Writable: true));

using var services = new ServiceCollection()
    .AddSingleton(store)
    .BuildServiceProvider();

var executor = new StepExecutor(services);
var result = await executor.ExecuteAsync(new RenameProject(1, "Launch"));
```

The result holds the project with the new name `Launch`.

If none of the steps in your operation needs a service, `new StepExecutor()` is enough.

# Runtime async

Foam works with the default compiler settings. The code that Foam generates is compiled in your project, and it runs faster with the runtime async feature of .NET 11. To turn the feature on, add this property to your project file:

```xml
<PropertyGroup>
  <Features>$(Features);runtime-async=on</Features>
</PropertyGroup>
```
