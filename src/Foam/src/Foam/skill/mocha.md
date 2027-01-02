# Steps as Mocha messages

Read [SKILL.md](SKILL.md) first. This page adds steps to its `ProjectTracker` project, which also references `Mocha.Mediator`. For depth, see the [Mocha guide](../hosting.md#mocha).

Use this page when the application already sends messages through Mocha's `ISender`. A step becomes a message when its record implements one Mocha message interface. Foam generates the handler.

## Choose the interface

| The step                         | Interface                    |
| -------------------------------- | ---------------------------- |
| Reads, and can fail or not       | `IQuery<TheStep.Result>`     |
| Writes, and can fail or not      | `ICommand<TheStep.Result>`   |
| Cannot fail and returns `T`      | `IQuery<T>` or `ICommand<T>` |
| Cannot fail and returns no value | `ICommand`                   |

`TheStep.Result` is the generated result type. Its cases are the value and each error, the same as with the executor. An interface that leaves out a possible error is [FOAM601](../diagnostics/foam601.md).

```csharp
// Messages.cs
using Mocha.Mediator;

[assembly: MediatorModule("Projects")]

namespace ProjectTracker;

[Step]
public sealed partial record GetProject(int Id) : IQuery<GetProject.Result>
{
    private IStep<Project> Execute() => Projects.GetById(Id);
}

[Step]
public sealed partial record ChangeProjectName(int Id, string Name) : ICommand<ChangeProjectName.Result>
{
    private IStep<Project> Execute() => new RenameProject(Id, Name);
}
```

## Register and send

Foam generates one registration method for each project. `MediatorModule("Projects")` names it `AddProjectsSteps`. Create the message with `new` and send it:

```csharp
// ProjectMessages.cs
using Microsoft.Extensions.DependencyInjection;
using Mocha.Mediator;

namespace ProjectTracker;

public static class ProjectRegistration
{
    public static void AddProjects(this IServiceCollection services)
    {
        services.AddSingleton<ProjectStore>();
        services.AddMediator().AddProjectsSteps();
    }
}

public sealed class ProjectSender(ISender sender)
{
    public async Task<string> RenameAsync(int id, string name, CancellationToken cancellationToken)
        => await sender.SendAsync(new ChangeProjectName(id, name), cancellationToken) switch
        {
            Project project => $"Renamed to {project.Name}",
            ProjectNotFound missing => $"Project {missing.Id} is missing",
            AccessDenied denied => $"Project {denied.Id} is read-only"
        };
}
```

Send a query with `sender.QueryAsync(new GetProject(1), cancellationToken)`.

## Follow the message rules

- **Send at the edge, compose inside.** Inside a composition, create the operation directly: `new GetProject(Id).Then(...)`. The step then runs in the same plan, and the build checks its errors and conditions. Only the outer message goes through Mocha's pipeline.
- **To send a message from a step, write a leaf** that takes `ISender` as a parameter of `Execute` and translates the response into its own `Ok` and `Error`.
- **A message starts with no facts and no scoped resources.** Run the check and open the transaction inside its `Execute`. A `[Requires<...>]` on a message is [FOAM603](../diagnostics/foam603.md), and a missing resource is [FOAM502](../diagnostics/foam502.md).
- **A returned error rolls back a mediator transaction.** With `UseEntityFrameworkTransactions`, the generated registration checks the final result. If the step recovers with `OrElse` and returns success, the transaction commits. To skip the transaction for a command, configure `ShouldCreateTransaction` to return `false` for it. This check does not apply to message bus handlers.
- **One interface for each step.** Two message interfaces are [FOAM602](../diagnostics/foam602.md).
- **Keep the names `Result`, `Error` and `Handler` free** on a message record. Foam generates them.
- **Steps and handwritten handlers can share a project.** The `Mocha.Analyzers` package generates its own registration method for the handwritten handlers. Call it next to `AddProjectsSteps`.
