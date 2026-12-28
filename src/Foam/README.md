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

[Write your first step](https://chillicream.com/docs/foam/first-step) to see how a caller handles a missing project, then [add the check](https://chillicream.com/docs/foam/conditions) and see the build fail without it.

## Run the finished example

Use the .NET 11 SDK. From `src/Foam`, run the [Projects example](examples/Projects).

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

- [Compose steps](https://chillicream.com/docs/foam/composition) with query syntax or fluent methods, and [handle one kind of failure](https://chillicream.com/docs/foam/errors/handling-errors).
- [Reuse a permission check](https://chillicream.com/docs/foam/conditions) when more than one operation needs the same permission.
- [Run steps from your app](https://chillicream.com/docs/foam/running-steps) with services and cancellation. Match the outcomes your caller can receive.
- [Replace a step in a test](https://chillicream.com/docs/foam/testing#replace-a-step) to make a lookup return fixed data or a check fail.
- [Run a catalog API](examples/Catalog) that chains lookups, returns typed errors, and checks writes before saving.

## Optional integrations and tools

- [Retry](https://chillicream.com/docs/foam/errors/retry) when storage can be busy, and [manage resources](https://chillicream.com/docs/foam/resources) when work needs cleanup. The [Transactions example](examples/Transactions) does both. [Write a wrapper](https://chillicream.com/docs/foam/wrapping-steps) to share a resource boundary or count calls.
- [Return a step from a Minimal API handler](https://chillicream.com/docs/foam/hosting#http-endpoints) with `Foam.AspNetCore`. Use `MapError` to choose the HTTP response for each expected error.
- [Dispatch a step through Mocha](https://chillicream.com/docs/foam/hosting#mocha) if your app already uses its mediator.
- [Return a step from a Hot Chocolate resolver](https://chillicream.com/docs/foam/hot-chocolate). The [GraphQL example](examples/HotChocolate) shows queries, mutations, object fields and a node resolver.
- [Observe steps](https://chillicream.com/docs/foam/observing-steps) with OpenTelemetry traces and metrics, or write a listener to log selected calls.
- [Look up a build diagnostic](https://chillicream.com/docs/foam/diagnostics) by code.

The source of these guides is in [`website/content/docs/foam`](../../website/content/docs/foam). The `Foam` package holds a copy in `docs/`. For work on Foam itself, see the [implementation guide](../../docs/foam/architecture.md), [how to write a diagnostic](../../docs/foam/diagnostic-messages.md) and the [benchmark instructions](../../docs/foam/benchmarks.md).
