---
title: "Hosting"
description: "Run Foam operations from an HTTP endpoint, through the Mocha mediator or from a Hot Chocolate resolver."
---

You can call a Foam operation from an HTTP endpoint, send it as a message through the Mocha mediator or return it from a Hot Chocolate resolver. The operation stays the same. What changes is how the caller receives its value or an expected error.

# HTTP endpoints

Inject `IStepExecutor` into the endpoint, run the operation and map each outcome to an HTTP response. For ASP.NET Core to provide the executor, register Foam once with `services.AddFoam()`.

In the following example, `RenameProject` loads a project, checks that it may be edited and saves its new name.

```csharp
app.MapPut("/projects/{id:int}", async (
    int id, string name, IStepExecutor executor, CancellationToken ct)
    => await executor.ExecuteAsync(RenameProject(id, name), ct) switch
    {
        Project project => Results.Ok(project),
        AccessDenied => Results.StatusCode(403),
        ProjectNotFound => Results.NotFound()
    });
```

The call to `RenameProject(id, name)` only creates the step, while `ExecuteAsync` runs it.

If you later add another expected error to the operation, the compiler warns you that the `switch` does not handle it.

Exceptions are not cases in the `switch`. They go to your application's usual [exception handling](./running-steps.md#unexpected-exceptions).

# Mocha

In an application that uses the [Mocha mediator](../mocha/mediator/index.md), a Foam step can itself be the message that you send. Foam generates the handler that runs the step, so you do not have to write one that only forwards the call. The step also goes through your mediator's middleware like any other message.

To use this integration, the project that contains your steps needs the `Mocha.Mediator` package. If you also write Mocha handlers yourself and use the `Mocha.Analyzers` package to register them, you can keep them in the same C# project as your steps. Mocha then generates one registration method for your handlers and Foam generates [another one for the steps](#register-the-steps), so call both.

## Turn a step into a query or a command

Add `IQuery<TResponse>` to a step that reads data, or `ICommand<TResponse>` to a step that changes data.

In the following query, `GetProject` loads a project by its ID. The sender receives `GetProject.Result`, a type that Foam generates. It holds either the `Project` or the expected error `ProjectNotFound`.

```csharp
using Mocha.Mediator;

[Step]
public sealed partial record GetProject(int Id)
    : IQuery<GetProject.Result>
{
    private IStep<Project> Execute() => GetProjectById(Id);
}
```

`GetProject` only calls `GetProjectById`. This way, the lookup itself does not depend on Mocha, and other operations can keep using it.

To make `RenameProject` a command, add `ICommand<TResponse>` to its record. Its `Execute` method stays the same.

<SyntaxTabs>
<Linq>

```csharp
using Mocha.Mediator;

[Step]
public sealed partial record RenameProject(int Id, string Name)
    : ICommand<RenameProject.Result>
{
    private IStep<Project> Execute()
        => from project in GetProjectById(Id)
           where CanWrite(project)
           from renamed in Rename(project, Name)
           select renamed;
}
```

</Linq>
<Fluent>

```csharp
using Mocha.Mediator;

[Step]
public sealed partial record RenameProject(int Id, string Name)
    : ICommand<RenameProject.Result>
{
    private IStep<Project> Execute()
        => GetProjectById(Id)
            .Do(project => CanWrite(project))
            .Then(project => Rename(project, Name));
}
```

</Fluent>
</SyntaxTabs>

## Choose the response type

Use the generated `Result` as the response whenever a step can return an expected error. A response of type `Project`, for example, has no place for a `ProjectNotFound` error. Declaring `GetProject` as `IQuery<Project>` therefore fails the build with [FOAM601](./diagnostics/foam601.md):

```text wrap
error FOAM601: Message 'GetProject' cannot expose response 'Projects.Project'. Execute produces 'global::Projects.Project' and can fail with 'global::Projects.ProjectNotFound'. Use the generated result as the response: 'IQuery<GetProject.Result>'.
```

If a step has no expected errors, you can use the type of its value instead, for example `IQuery<Project>`. The type must match exactly, including whether it is nullable. If the step does not return a value either, use `ICommand` without a type argument.

Both Foam and `Mocha.Mediator` define a type named `Unit`, so a file that imports both namespaces cannot use `Result<Unit>`. In such a file, leave out the `using` directive for `Mocha.Mediator` and write `Mocha.Mediator.ICommand` in full.

## Register the steps

For each C# project that contains steps used as messages, Foam generates one method that registers the handlers for all those steps.

You can choose the name of this method with an assembly attribute. Place it in any file, once per C# project.

```csharp
[assembly: Mocha.Mediator.MediatorModule("Project")]
```

With this attribute, the generated method is called `AddProjectSteps`. Without the attribute, Foam uses the last part of the assembly name, so an assembly named `Shop.Catalog` gets a method called `AddCatalogSteps`.

You still need to register the services that your steps use, such as `ProjectStore`, the application's own service for finding and saving projects:

```csharp
services.AddScoped<ProjectStore>();
services.AddMediator().AddProjectSteps();
```

The call to `AddProjectSteps` also registers Foam, so you do not need a separate call to `AddFoam()` for the mediator.

## Send the message

To send a query through Mocha, inject `ISender` and pass the step to `QueryAsync`:

```csharp
app.MapGet("/projects/{id:int}", async (
    int id, ISender sender, CancellationToken ct)
    => await sender.QueryAsync(GetProject(id), ct) switch
    {
        Project project => Results.Ok(project),
        ProjectNotFound => Results.NotFound()
    });
```

For a command, call `SendAsync` instead, for example `sender.SendAsync(RenameProject(id, name), ct)`.

The result is the same as when you run the step with an [executor](./running-steps.md). The steps get their services from the service scope that Mocha supplies. Exceptions, including those from cancellation, go back to the code that sent the message.

[Tracing and listeners](./observing-steps.md) that you register with `AddFoam()` also observe the steps of a message. To [check the registered services at startup](./running-steps.md#check-services-at-startup), call `services.AddFoam().ValidateOnStart()` as usual, because `AddProjectSteps` does not check them.

## Send a message from a step

A leaf can also send a message itself. Take `ISender` as a parameter of `Execute`, await the response and return its errors with `Error(...)`. The message goes through Mocha's middleware, and Foam sees only the errors that your step returns.

# Hot Chocolate

A Hot Chocolate resolver can return the step itself. Hot Chocolate runs it and gives the field the type of the step's value. See [Hot Chocolate](./hot-chocolate.md) for a query and a mutation that use the same lookup and report a missing project in different ways.

# Planned: return a step from an endpoint

<FeatureStatus status="planned" />

The plan is to let a Minimal API endpoint return a step directly and have the framework run it. This does not work yet. For now, inject the executor and call it yourself.

This endpoint would create and return the step for looking up a project by its ID, leaving ASP.NET Core to run it:

```csharp
app.MapGet("/projects/{id}", (int id) => GetProjectById(id));
```
