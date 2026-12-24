---
title: "Your First Step"
description: "Write two Foam steps that load and rename a project, combine them into one operation, and run it for a project that exists and one that does not."
---

On this page, you will write your first Foam operation and run it in a console app. The operation renames a project. In Foam, a step does one job, and you write it as a C# record. An operation is a step that combines other steps. Your operation will use two steps: the first loads a project by its ID, and the second saves it with a new name.

# Set up the files

The examples need a .NET 11 console project that already references Foam and has implicit usings enabled. Foam is still in development and is not available on NuGet yet, so for now you can only read along.

The program also needs a package for dependency injection. Add it with `dotnet add package Microsoft.Extensions.DependencyInjection`.

Create two files, `Steps.cs` and `Program.cs`. All the code goes into `Steps.cs`, below the namespace declaration, until you reach the section _Run the operation_, where you fill in `Program.cs`.

Start `Steps.cs` with these lines:

```csharp
using Foam;
using static Foam.Flow;
using static Projects.Steps;

namespace Projects;
```

The two `using static` directives let you call methods by name alone. A step uses `Ok` and `Error` from `Foam.Flow` to return a value or an expected error. `Projects.Steps` contains a method that Foam generates for each step you write.

Your editor may mark the import of `Projects.Steps` as an error for now. Foam has nothing to generate until you write your first step.

# Add the project and its store

The project, the error and the store are ordinary C# types that use nothing from Foam.

When a project is not found, the caller gets a `ProjectNotFound` error carrying the requested ID.

```csharp
public sealed record Project(int Id, string Name, bool Writable);

public sealed record ProjectNotFound(int Id);
```

`ProjectStore` keeps the projects in a dictionary in memory, so the example needs no database.

```csharp
public sealed class ProjectStore
{
    private readonly Dictionary<int, Project> _projects = [];

    public Project? Find(int id) => _projects.GetValueOrDefault(id);

    public void Save(Project project) => _projects[project.Id] = project;
}
```

When there is no project with the requested ID, `Find` returns `null`.

# Load a project

You write a step as a `partial` record marked with the `[Step]` attribute and put its work in a private `Execute` method. A small step like this one can be a `readonly` record struct. [Writing Steps](./writing-steps.md#choose-a-record-struct-or-a-record-class) explains when to use a record class instead.

The first step of the operation looks up a project by its ID:

```csharp
[Step]
public readonly partial record struct GetProjectById(int Id)
{
    private Result<Project> Execute(ProjectStore store)
        => store.Find(Id) is { } project
            ? Ok(project)
            : Error(new ProjectNotFound(Id));
}
```

The record is `partial` because Foam generates the rest of it, along with a method named `GetProjectById` that creates the step.

The caller chooses which project to load, so `Id` is a parameter of the record. `ProjectStore` is a parameter of `Execute` because Foam gets it from your service provider when the step runs.

The return type `Result<Project>` means that the step returns either a project with `Ok` or an error with `Error`. `ProjectNotFound` is an expected error: the step returns it as a value for the caller to handle rather than throwing an exception.

# Save a new name

The second step, `Rename`, saves a project under a new name. It takes the loaded project rather than its ID, so it does not have to load the project again or handle the case where the project is missing.

```csharp
[Step]
public readonly partial record struct Rename(Project Project, string Name)
{
    private Project Execute(ProjectStore store)
    {
        var updated = Project with { Name = Name };
        store.Save(updated);
        return updated;
    }
}
```

The return type is `Project` rather than `Result<Project>` because saving to this store has no expected error.

# Combine the steps

`RenameProject` combines the two steps so that a caller can rename a project using only its ID and a new name. The two tabs show the same operation, once as a LINQ query and once with method calls. Add only one of these versions to `Steps.cs`.

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record RenameProject(int Id, string Name)
{
    private IStep<Project> Execute()
        => from project in GetProjectById(Id)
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
            .Then(project => Rename(project, Name));
}
```

</Fluent>
</SyntaxTabs>

Unlike the first two steps, this `Execute` method does no work itself. It returns an `IStep<Project>`, a description of the steps to run. Calling `GetProjectById(Id)` creates a step and does not load anything yet.

In the LINQ version, each `from` line adds a step and gives a name to the value it returns. In the fluent version, `Then` passes that value to the next step.

When the operation runs, the lookup supplies the project to `Rename`. If the lookup returns an error instead, `Rename` does not run.

# Run the operation

To run an operation, pass it to the `ExecuteAsync` method of an executor. When you create a `StepExecutor`, you give it a service provider from which the steps can get the store.

The following `Program.cs` saves one project with the ID `1` and then tries to rename the projects with the IDs `1` and `99`.

```csharp
using Foam;
using Microsoft.Extensions.DependencyInjection;
using Projects;
using static Projects.Steps;

var store = new ProjectStore();
store.Save(new Project(1, "Draft", Writable: true));

var services = new ServiceCollection()
    .AddSingleton(store)
    .BuildServiceProvider();
var executor = new StepExecutor(services);

foreach (var id in new[] { 1, 99 })
{
    Console.WriteLine(
        await executor.ExecuteAsync(RenameProject(id, "Launch")) switch
        {
            Project project => $"Renamed to {project.Name}",
            ProjectNotFound missing => $"Cannot find {missing.Id}"
        });
}
```

The program prints:

```text wrap
Renamed to Launch
Cannot find 99
```

Since there is no project with the ID `99`, `GetProjectById` returns a `ProjectNotFound` error.

Foam works out at build time which expected errors can reach the caller and uses that information to generate a result type for `RenameProject`. This type is a C# union with two cases: `Project` and `ProjectNotFound`. The compiler knows both, so the `switch` needs no default case, even though `RenameProject` never mentions `ProjectNotFound` itself.

In an application, you get the executor from dependency injection, as shown in [Running Steps](./running-steps.md).

# What this operation does not check

The operation renames every project it finds, even one that is marked as read-only. To mark the project as read-only with `Writable: false`, replace the line in `Program.cs` that saves it:

```csharp
store.Save(new Project(1, "Draft", Writable: false));
```

The first call still prints `Renamed to Launch` because no step reads the flag.

[Conditions](./conditions/index.md) shows how to write a step that checks the flag and how to make `Rename` require that check. An operation that leaves it out then no longer builds.

You can also learn how to [write an async step](./writing-steps.md) or explore more ways to [combine steps](./composition/index.md).
