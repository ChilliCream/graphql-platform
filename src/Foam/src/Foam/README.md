# Foam

Foam is a .NET library for composing operations from C# steps. This example loads a project or returns a typed `ProjectNotFound` error. When another operation needs the project, you can reuse the lookup and choose what happens next. The package includes the runtime, generator, and analyzer.

## Try a lookup

Use the .NET 11 SDK and a console app targeting `net11.0` with implicit imports enabled. After adding Foam to the project, replace `Program.cs` with this example.

```csharp
using Foam;
using static Foam.Flow;

var executor = new StepExecutor();
foreach (var id in new[] { 1, 2 })
{
    var message = await executor.ExecuteAsync(Projects.GetById(id)) switch
    {
        Project project => project.Name,
        ProjectNotFound missing => $"Project {missing.Id} is missing"
    };
    Console.WriteLine(message);
}

internal sealed record Project(int Id, string Name);
internal sealed record ProjectNotFound(int Id);

internal static partial class Projects
{
    [Step]
    internal readonly partial record struct GetById(int Id)
    {
        private Result<Project> Execute()
            => Id == 1
                ? Ok(new Project(Id, "Draft"))
                : Error(new ProjectNotFound(Id));
    }
}
```

Run `dotnet run`. You should see

```text
Draft
Project 2 is missing
```

`Projects.GetById(id)` constructs the step using its generated factory. `StepExecutor.ExecuteAsync` runs it and returns a result whose cases are the `Project` and each declared error, so one `switch` handles every outcome. A failed lookup carries the original `ProjectNotFound`. For a single check, read `IsOk`, then `Value` or `Error`; `Value` throws on a failed result. Import the namespace that contains the group.

## Compose another step from the lookup

Add this declaration at the end of `Program.cs`.

```csharp
[Step]
internal sealed partial record ProjectTitle(int Id)
{
    private IStep<string> Execute()
        => Projects.GetById(Id).Map(project => project.Name);
}
```

Add these lines just below `var executor = new StepExecutor();`.

```csharp
var title = await executor.ExecuteAsync(new ProjectTitle(1));
Console.WriteLine(title.IsOk ? title.Value : "Unknown project");
```

The new call prints `Draft`. Try `new ProjectTitle(2)` to see `Unknown project`. `Map` reads the name only after a successful lookup. The composition passes a failed lookup to the caller, which decides what to display.

## Use an existing Mocha mediator

If the project references `Mocha.Mediator`, the top-level query `ProjectTitle` can implement `Mocha.Mediator.IQuery<ProjectTitle.Result>` or the corresponding command interface. The record keeps its `Execute` method. Foam generates the nested handler and a registration extension. With `[assembly: Mocha.Mediator.MediatorModule("Project")]`, register the handlers with `services.AddMediator().AddProjectSteps()`.

The project can also contain handwritten Mocha handlers. If it uses `Mocha.Analyzers`, Mocha generates a registration extension of its own for them, here `AddProject()`. Call both extensions.
