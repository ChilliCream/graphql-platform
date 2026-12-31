---
title: "Foam"
metaTitle: "Foam: Business Logic the Compiler Checks"
description: "Write .NET business logic as small steps, see which errors the caller can get, and let the build fail when a required check is missing."
---

Foam is a .NET library for writing business logic as small steps. A **step** does one job, such as loading a project or checking a permission. An **operation** is a step that describes a larger task, such as renaming a project: which steps run, and when the task succeeds or fails.

When something goes wrong that the caller can handle, such as a missing project, a step returns an **expected error** instead of throwing an exception. At build time, Foam works out which of these errors an operation can return, so the caller knows what to handle.

A step can also require a check. The step that saves a project, for example, can require a permission check on that project. If an operation leaves out the check, the build fails.

> [!NOTE]
> Foam is still in development and is not yet available on NuGet. It requires .NET 11 and C# 15. These pages show the API as it is being built.

# Write a step

You write a step as a `partial` record marked with `[Step]` and give it a private `Execute` method.

This example loads a project by its ID and returns an error if none exists. `ProjectStore` is your application's class for finding and saving projects. You register it with your service provider like any other service.

```csharp
public sealed record Project(int Id, string Name, bool Writable);

public sealed record ProjectNotFound(int Id);

public static partial class Projects
{
    [Step]
    public readonly partial record struct GetById(int Id)
    {
        private Result<Project> Execute(ProjectStore store)
            => store.Find(Id) is { } project
                ? Ok(project)
                : Error(new ProjectNotFound(Id));
    }
}
```

The caller chooses `Id`, so it belongs in the record's parameters. Services like `ProjectStore` are parameters of `Execute` because Foam gets them from the service provider.

`Result<Project>` means the step returns either a project with `Ok` or an expected error with `Error`.

The `Projects` group holds the steps you share across operations. Foam generates a method on the group with the same name as the record. Calling `Projects.GetById(1)` creates the step without `new`, but does not load the project yet. [Your First Step](./first-step.md) shows the imports this code needs.

# Combine steps into an operation

The `Execute` method of `RenameProject` returns an `IStep<Project>` that describes which steps to run and how values pass between them. It leaves the work to three steps:

1. `Projects.GetById` loads the project.
2. `Projects.CanWrite` checks whether you may edit it.
3. `Projects.Write.Rename` saves the new name.

You will see the code of `Projects.CanWrite` and `Projects.Write.Rename` further down this page. The two tabs show the two ways to [combine steps](./composition/index.md), and you can use whichever you prefer.

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record RenameProject(int Id, string Name)
{
    private IStep<Project> Execute()
        => from project in Projects.GetById(Id)
           where Projects.CanWrite(project)
           from renamed in Projects.Write.Rename(project, Name)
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
        => Projects.GetById(Id)
            .Do(project => Projects.CanWrite(project))
            .Then(project => Projects.Write.Rename(project, Name));
}
```

</Fluent>
</SyntaxTabs>

`Projects.CanWrite` does not return `true` or `false`. It either succeeds or returns an `AccessDenied` error. That is why `where` does not filter anything here. Like `.Do` in the Fluent version, it runs the check and continues with the same project if the check succeeds.

`RenameProject` does not handle the errors of its steps, so the first error stops the operation and goes to the caller. If `Projects.CanWrite` denies access, `Projects.Write.Rename` never runs and nothing is saved.

# Run the operation and handle each error

An executor runs the steps of an operation and returns its result. Register Foam with `services.AddFoam()`, inject `IStepExecutor` and pass the operation to `ExecuteAsync`.

This example shows an application service that runs `RenameProject` and turns each outcome into a message:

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

`ExecuteAsync` returns a `RenameProject.Result`. Foam generates this C# union type from the steps of the operation. It contains the success value and every expected error that can reach the caller.

Because the compiler knows all the cases, the `switch` needs no default case. If you later add a step with a new error, the compiler warns you that the `switch` does not handle it.

Your code can still throw [exceptions](./errors/index.md#expected-errors-and-exceptions), for example when a database connection breaks. Foam neither lists them in the result type nor turns them into results.

# Require a check before a write

The `Projects.Write.Rename` step can require that its project is writable. This way, an operation that forgets the permission check does not build.

The empty class `Writable` gives this condition a name, and `Projects.CanWrite` is the step that checks it:

```csharp
public sealed record AccessDenied(int Id);

public static partial class Projects
{
    private sealed class Writable;

    [Step]
    public sealed partial record CanWrite(
        [Ensures<Writable>] Project Project)
    {
        private static bool IsWritable([Proves<Writable>] Project project) => project.Writable;

        private IStep<Unit> Execute()
            => IsWritable(Project)
                ? Ok()
                : Error(new AccessDenied(Project.Id));
    }
}
```

`[Proves<Writable>]` tells Foam to trust `IsWritable` when it returns `true`. With `[Ensures<Writable>]`, Foam checks that `Projects.CanWrite` succeeds only on that answer.

`Projects.CanWrite` is an operation too. It calls no other step. Instead, it uses the answer from `IsWritable` to choose between success and an error. Its `Execute` returns `IStep<Unit>` because there is no value to pass back on success.

The `Projects.Write.Rename` step saves the project with its new name:

```csharp
public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Rename(
            [Requires<Writable>] Project Project, string Name)
        {
            private Project Execute(ProjectStore store)
            {
                var updated = Project with { Name = Name };
                store.Save(updated);
                return updated;
            }
        }
    }
}
```

`[Requires<Writable>]` is a precondition. The project must be known to be writable before `Projects.Write.Rename` runs in an operation. Any step that establishes the condition can satisfy this requirement, not only `Projects.CanWrite`. Since `Projects.Write.Rename` has no expected error, it returns a plain `Project`.

Remove the `Projects.CanWrite` check from `RenameProject`, and the build fails with this [FOAM401](./diagnostics/foam401.md) error from Foam:

```text wrap
error FOAM401: 'Projects.Write.Rename(project, Name)' requires 'Writable' on input 'Project' with value 'project'.
```

A check on a different project does not count. If an operation has branches, the condition must hold on every path that leads to `Projects.Write.Rename`. See [Conditions](./conditions/index.md#requires-ensures-and-proves) for a guide to the three attributes.

Pass `RenameProject` to the executor so that the lookup and check run before the write. Passing `Projects.Write.Rename` directly is a build error, [FOAM410](./diagnostics/foam410.md).

## What Foam does not check

Foam cannot tell whether `IsWritable` reads the right property. [Test `Projects.CanWrite`](./testing.md#test-a-check) with a writable project and a read-only one.

# Where to start

Start with [Your First Step](./first-step.md), where you build and run an operation that loads a project and saves its new name. That page uses a simpler version of `Projects.Write.Rename` which does not require a permission check yet, so the operation builds without one.

The [Visual Guide](./visual-guide.md) uses animations to show what happens when steps succeed, fail or take too long.
