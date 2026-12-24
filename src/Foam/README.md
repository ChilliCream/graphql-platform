# Foam

When someone renames a project, your application loads it, checks whether they can edit it, and saves the new name. With Foam, you can compose those three C# steps into one operation.

```csharp
using Foam;
using static Projects.Steps;

namespace Projects;

[Step]
public sealed partial record RenameProject(int Id, string Name)
{
    private IStep<Project> Execute()
        => GetProjectById(Id)
            .Do(project => CanWrite(project))
            .Then(project => Rename(project, Name));
}
```

If the project disappeared, the caller gets `ProjectNotFound`. If the check denies access, the caller gets `AccessDenied`. The write runs only after both steps succeed. If someone removes the check, Foam reports a build error at the write that requires it.

Call `await executor.ExecuteAsync(RenameProject(1, "Launch"), cancellationToken)` with `using Foam;`, `using static Projects.Steps;`, and an `IStepExecutor` from `services.AddFoam()`. In a script or a console app, pass the services to the executor: `new StepExecutor(new ProjectStore())`. The leaves get their services from the `IServiceProvider` given to `new StepExecutor(...)`, or from the current scope when `AddFoam()` supplies the executor.

[Write your first step](docs/getting-started.md) to see how a caller handles a missing project, then build the rename and try removing its check.

## Run the finished example

Use the .NET 11 SDK. From `Foam/`, run the [Projects example](examples/Projects).

```sh
dotnet run --project examples/Projects
```

```text
Before: Draft
Renamed to Launch
Project 2 is read-only
Project 3 is missing
Launch
Preview
Plan: Then
```

The example uses an in-memory store. The final title lookup prints `Launch` because the first rename saved it. The preview shows how a separate caller can handle a missing project.

## Build on the example

- [Compose steps](docs/composition.md) with query syntax or fluent methods. Follow the values through the rename and handle one kind of failure.
- [Reuse a permission check](docs/conditions.md) when more than one operation needs the same permission.
- [Run steps from your app](docs/dispatch.md) with services and cancellation. Match the outcomes your caller can receive.
- [Replace a step in a test](docs/testing.md) to make a lookup return fixed data or a check fail.
- [Run a catalog API](examples/Catalog) that chains lookups, returns typed errors, and checks writes before saving.

## Optional integrations and tools

- [Retry and manage resources](docs/resources.md) when storage can be busy or work needs cleanup. [Write a wrapper](docs/wrapping-steps.md) to share a resource boundary or count calls.
- [Dispatch a step through Mocha](docs/mocha.md) if your app already uses its mediator.
- [Observe steps](docs/observing-steps.md) with a listener that times, logs or traces the calls you select.
- [Look up a build diagnostic](docs/diagnostics.md) by code.

For work on Foam itself, see the [implementation guide](docs/architecture.md) and [benchmark instructions](docs/benchmarks.md).
