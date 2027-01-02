---
title: "Hosting"
description: "Run Foam operations from an HTTP endpoint, through the Mocha mediator or from a Hot Chocolate resolver."
---

You can call a Foam operation from an HTTP endpoint, send it as a message through the Mocha mediator or return it from a Hot Chocolate resolver. The operation stays the same. What changes is how the caller receives its value or an expected error.

# HTTP endpoints

An ASP.NET Core Minimal API handler can return a step. The `Foam.AspNetCore` package runs it and writes the HTTP response.

Add the package to your web project. This endpoint looks up a project by ID and returns 404 if the project is missing:

```csharp
app.MapGet("/projects/{id:int}", (int id) => Projects.GetById(id))
    .MapError((ProjectNotFound error) => TypedResults.NotFound(error));
```

ASP.NET Core binds the handler parameters as usual. Here it takes `id` from the route. If the lookup succeeds, the caller gets 200 and the project as JSON. A step that returns `Unit` gives 204 with no body. A string is sent as text, and an `IResult` writes its own response.

You don't need `AddFoam()` for a step endpoint. Register the services your steps use, such as `ProjectStore`. Foam takes them from the request scope and passes the request's cancellation token to the step.

## Map expected errors

Use `MapError` on the app to share a response across endpoints. A route group can set its own response, and a single route can override it. The nearest mapping wins.

Here a missing project gives 404 across the app. In the projects group, `AccessDenied` gives 403. The rename route overrides that response with 404 to hide the existence of a read-only project:

```csharp
app.MapError((ProjectNotFound error) => TypedResults.NotFound());

var projects = app.MapGroup("/projects");
projects.MapError((AccessDenied error) => TypedResults.StatusCode(403));
projects.MapGet("/{id:int}", (int id) => Projects.GetById(id));
projects.MapPut("/{id:int}", (int id, string name) => new RenameProject(id, name))
    .MapError((AccessDenied error) => TypedResults.NotFound());
```

A mapping for a base type covers derived errors too. Foam looks at the actual error type first, so a route can give a derived error its own response. Exceptions still go to your application's [exception handler](./running-steps.md#unexpected-exceptions).

## Check the mappings at startup

Foam checks that every expected error has a response before the server starts listening. Remove `MapError` from the first example and [FOAM931](./diagnostics/foam931.md) names the route and the missing mapping:

```text wrap
[FOAM931] An endpoint has no response for an error of its step. 'GET /projects/{id:int}' has no MapError for 'ProjectTracker.ProjectNotFound'. Call 'MapError((ProjectNotFound error) => ...)' on the app, the route group or the route. See https://chillicream.com/docs/foam/diagnostics/foam931 or docs/diagnostics/foam931.md in the Foam package.
```

If all your step endpoints are in route groups and the app itself has no `MapError`, the check runs just after the server starts. A missing mapping then stops the app with exit code 1.

## Describe responses in OpenAPI

OpenAPI shows the step's value, not the step record. Write the error type on the lambda parameter as in the first example. That lets Foam get the 404 status and response type from `TypedResults.NotFound(error)`.

For `TypedResults.Json` and `TypedResults.Problem`, the status is a value you choose at run time. Describe it on the route. This version of the rename endpoint returns the error as JSON for 403 and problem details for 404:

```csharp
app.MapPut("/projects/{id:int}", (int id, string name) => new RenameProject(id, name))
    .MapError((AccessDenied error) => TypedResults.Json(error, statusCode: 403))
    .MapError((ProjectNotFound error) => TypedResults.Problem(statusCode: 404))
    .Produces<AccessDenied>(403)
    .ProducesProblem(404);
```

## Choose a different success response

Keep an ordinary handler with `IStepExecutor` when you need to set the success status or headers yourself. Register the executor with `builder.Services.AddFoam()` before building the app. Here `Projects.Write.Create` takes a name and returns the saved project with its new ID. The handler returns 201 with the project's URL in the `Location` header:

```csharp
app.MapPost("/projects", async (
    string name, IStepExecutor executor, CancellationToken ct) =>
{
    var result = await executor.ExecuteAsync(Projects.Write.Create(name), ct);
    return TypedResults.Created($"/projects/{result.Value.Id}", result.Value);
});
```

If the step can fail, [switch on its result](./running-steps.md) to choose the response for each error. `MapError` applies only to handlers that return a step.

## Limits of step handlers

Foam reports these handlers as build errors.

| What doesn't work                                  | What to write instead                                                                                        | Diagnostic                          |
| -------------------------------------------------- | ------------------------------------------------------------------------------------------------------------ | ----------------------------------- |
| A method group                                     | Pass a lambda. Repeat attributes such as `[Authorize]` and any default values on the lambda.                 | [FOAM605](./diagnostics/foam605.md) |
| An `async` handler or a `Task` that returns a step | Return the step directly. Put asynchronous work in a leaf.                                                   | [FOAM605](./diagnostics/foam605.md) |
| A chain or wrapper                                 | Put the expression in a named `[Step]` and return that step.                                                 | [FOAM605](./diagnostics/foam605.md) |
| More than eight parameters                         | Group related inputs in one parameter marked `[AsParameters]`.                                               | [FOAM605](./diagnostics/foam605.md) |
| `Map`, `MapMethods` or `MapFallback`               | Use `MapGet`, `MapPost`, `MapPut`, `MapPatch` or `MapDelete`.                                                | [FOAM605](./diagnostics/foam605.md) |
| A step with `Requires`                             | Return the operation that runs the check first, such as `RenameProject` rather than `Projects.Write.Rename`. | [FOAM410](./diagnostics/foam410.md) |

## Publish with Native AOT

Step endpoints work with Native AOT.

- Register a `JsonSerializerContext` for request bodies, success values and errors.
- Call `Projects.GetById(id)` instead of `new Projects.GetById(id)` to avoid CS9144 when the step is in the same project.
- Use a class instead of a struct for `BindAsync` or `IEndpointParameterMetadataProvider` ([FOAM609](./diagnostics/foam609.md)).
- Bind individual form values instead of a whole form class ([FOAM609](./diagnostics/foam609.md)).

# Mocha

In an application that uses the [Mocha mediator](../mocha/mediator/index.md), a Foam step can itself be the message that you send. Foam generates the handler that runs the step, so you do not have to write one that only forwards the call. The step also goes through your mediator's middleware like any other message.

To use this integration, the project that contains your steps needs a version of `Mocha.Mediator` that provides `AddFailureCheck`. If you also write Mocha handlers yourself and use the `Mocha.Analyzers` package to register them, you can keep them in the same C# project as your steps. Mocha then generates one registration method for your handlers and Foam generates [another one for the steps](#register-the-steps), so call both.

## Turn a step into a query or a command

Add `IQuery<TResponse>` to a step that reads data, or `ICommand<TResponse>` to a step that changes data.

In the following query, `GetProject` loads a project by its ID. The sender receives `GetProject.Result`, a type that Foam generates. It holds either the `Project` or the expected error `ProjectNotFound`.

```csharp
using Mocha.Mediator;

[Step]
public sealed partial record GetProject(int Id)
    : IQuery<GetProject.Result>
{
    private IStep<Project> Execute() => Projects.GetById(Id);
}
```

`GetProject` only calls `Projects.GetById`. This way, the lookup itself does not depend on Mocha, and other operations can keep using it.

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
        => from project in Projects.GetById(Id)
           where Projects.CanWrite(project)
           from renamed in Projects.Write.Rename(project, Name)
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
        => Projects.GetById(Id)
            .Do(project => Projects.CanWrite(project))
            .Then(project => Projects.Write.Rename(project, Name));
}
```

</Fluent>
</SyntaxTabs>

## Choose the response type

Use the generated `Result` as the response whenever a step can return an expected error. A response of type `Project`, for example, has no place for a `ProjectNotFound` error. Declaring `GetProject` as `IQuery<Project>` therefore fails the build with [FOAM601](./diagnostics/foam601.md):

```text wrap
error FOAM601: Message 'GetProject' cannot expose response 'ProjectTracker.Project'. Execute produces 'global::ProjectTracker.Project' and can fail with 'global::ProjectTracker.ProjectNotFound'. Use the generated result as the response: 'IQuery<GetProject.Result>'.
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
    => await sender.QueryAsync(new GetProject(id), ct) switch
    {
        Project project => Results.Ok(project),
        ProjectNotFound => Results.NotFound()
    });
```

For a command, call `SendAsync` instead, for example `sender.SendAsync(new RenameProject(id, name), ct)`.

The result is the same as when you run the step with an [executor](./running-steps.md). The steps get their services from the service scope that Mocha supplies. Exceptions, including those from cancellation, go back to the code that sent the message.

[Tracing and listeners](./observing-steps.md) that you register with `AddFoam()` also observe the steps of a message. To [check the registered services at startup](./running-steps.md#check-services-at-startup), call `services.AddFoam().ValidateOnStart()` as usual, because `AddProjectSteps` does not check them.

## Roll back on a declared error

With `UseEntityFrameworkTransactions`, Mocha rolls back a command's transaction when the command returns a failed Foam result, just as it does when the command throws. The caller still receives the declared error. The generated `AddProjectSteps()` registers the check whether you call it before or after `UseEntityFrameworkTransactions`.

The transaction uses the final response. If the step handles an error with `OrElse` and returns success, or middleware inside the transaction replaces the failure with success, Mocha commits.

To keep writes from a command even when it returns a declared error, configure [`ShouldCreateTransaction`](../mocha/mediator/pipeline-and-middleware.md#customizing-transaction-scope) to return `false` for that command. Its saves then commit without a surrounding mediator transaction. The Foam check applies only to the mediator, not the message bus.

## Send a message from a step

A leaf can also send a message itself. Take `ISender` as a parameter of `Execute`, await the response and return its errors with `Error(...)`. The message goes through Mocha's middleware, and Foam sees only the errors that your step returns.

# Hot Chocolate

A Hot Chocolate resolver can return the step itself. Hot Chocolate runs it and gives the field the type of the step's value. See [Hot Chocolate](./hot-chocolate.md) for a query and a mutation that use the same lookup and report a missing project in different ways.
