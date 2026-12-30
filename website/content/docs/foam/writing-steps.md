---
title: "Writing Steps"
description: "What a Foam step can take and return, and how to call a database or an HTTP service from it."
---

A Foam step either does work itself (a **leaf**) or describes a plan (an **operation**). This page shows how to write a step as a record and how to keep a leaf [private to one operation](#write-a-step-as-a-private-method).

For a step that other operations can call, declare a `partial` record, mark it with `[Step]` and give it a private `Execute` method. In a leaf, `Execute` can use ordinary C# statements and `await` to query a database or call an HTTP service.

The values the caller chooses, such as an ID, are parameters of the record. The services the step needs from your application, such as a store or an HTTP client, are parameters of `Execute`. Foam supplies these services when the step runs, so the caller only needs to know which inputs to pass.

# Choose a return type

The return type of a step tells the caller what the step produces and whether it can fail with an expected error.

| `Execute` returns | Use it when                                                |
| ----------------- | ---------------------------------------------------------- |
| `Project`         | The step has no expected error.                            |
| `Result<Project>` | It can fail with an expected error.                        |
| `void`            | It has no value and no expected error.                     |
| `Result<Unit>`    | It has no value, but it can fail. `Unit` means "no value". |

Return `Error(...)` for an expected error that the caller can act on. Let other failures, such as a lost database connection, reach the caller as [unexpected exceptions](./running-steps.md#unexpected-exceptions).

A leaf that returns `Project` returns the project itself, while one that returns `Result<Project>` wraps it in `Ok(project)`. Both `Ok` and `Error` come from `using static Foam.Flow`.

Deleting a project produces no value, but the caller needs to know when the project does not exist, so the step returns `Result<Unit>`. Add a `Remove` method to your `ProjectStore` that returns `false` when the ID does not exist. `ProjectNotFound` is an error record you define in your application to carry that ID.

```csharp
[Step]
public readonly partial record struct DeleteProject(int Id)
{
    private Result<Unit> Execute(ProjectStore store)
        => store.Remove(Id)
            ? Ok()
            : Error(new ProjectNotFound(Id));
}
```

For asynchronous work, wrap the type from the table in `ValueTask<...>` or `Task<...>`, for example `ValueTask<Result<Project>>`. In place of `void`, use `ValueTask` or `Task` without a type argument.

## Return Ok and Error directly

When a step returns a `Result`, call `Ok` or `Error` directly where `Execute` returns. Foam reads these calls at build time to determine which errors the step can return to its caller.

This version of `DeleteProject` creates the result in a helper method:

<Dont title="Creates the result in a helper method (FOAM301)">

```csharp
[Step]
public readonly partial record struct DeleteProject(int Id)
{
    private Result<Unit> Execute(ProjectStore store)
        => Delete(store, Id);

    private static Result<Unit> Delete(ProjectStore store, int id)
        => store.Remove(id)
            ? Ok()
            : Error(new ProjectNotFound(id));
}
```

</Dont>

Foam does not look inside the helper method, so the build fails with [FOAM301](./diagnostics/foam301.md). In a `Result<Project>` step, writing `return project;` instead of `return Ok(project);` also produces FOAM301.

A helper method can still return an ordinary value, such as a `bool` or a nullable `Project`, which `Execute` then uses to decide whether to return `Ok` or `Error`.

The same applies when another class returns a `Result`. Foam cannot see which errors it contains, so read the result in the step and return each error with `Error(...)`.

## Return several kinds of success

A step can succeed in more than one way. If the caller needs to tell the outcomes apart, declare a C# union for them and use it as the value of the step:

```csharp
public sealed record Assigned;
public sealed record AlreadyAssigned;

[Step]
public readonly partial record struct Assign(bool AlreadyMember)
{
    public union Success(Assigned, AlreadyAssigned);

    private Result<Success> Execute()
        => AlreadyMember
            ? Ok<Success>(new AlreadyAssigned())
            : Ok<Success>(new Assigned());
}
```

An operation that calls `Assign` receives an `Assign.Success` and can use a `switch` to handle the two cases.

# Call an HTTP service

Keep the HTTP details in a class of your own and let the step decide what the answer means to its caller. `ProjectApi` is a class you write to wrap `HttpClient`. Its `FindAsync` method returns the project or `null` if the project does not exist.

`FetchProject` turns that `null` into `ProjectNotFound`:

```csharp
[Step]
public readonly partial record struct FetchProject(int Id)
{
    private async ValueTask<Result<Project>> Execute(
        ProjectApi api, CancellationToken cancellationToken)
        => await api.FindAsync(Id, cancellationToken) is { } project
            ? Ok(project)
            : Error(new ProjectNotFound(Id));
}
```

Callers can handle a missing project without knowing how the HTTP service reports it. If the client throws an exception, for example on a 500 response, the exception reaches the caller rather than becoming `ProjectNotFound`.

Register `ProjectApi` like any other typed HTTP client:

```csharp
services.AddHttpClient<ProjectApi>(
    http => http.BaseAddress = new Uri("https://api.example.com/"));
```

## Pass on the cancellation token

Add a `CancellationToken` parameter to `Execute` and pass it to every call that accepts one, as in `api.FindAsync(Id, cancellationToken)`. Foam supplies the token of the current run. For request cancellation to reach the step, the caller must pass the request's token to `ExecuteAsync`.

Without the token in the client call, neither a canceled request nor a [timeout](./errors/timeout.md) can stop the call.

# Query a database

A leaf can take your `DbContext` as a parameter of `Execute` and query it directly. This example uses your own `AppDbContext` class to load a project by its ID with Entity Framework Core.

```csharp
[Step]
public sealed partial record GetStoredProjectById(int Id)
{
    private async ValueTask<Result<Project>> Execute(
        AppDbContext database, CancellationToken cancellationToken)
    {
        var project = await database.Set<Project>()
            .FirstOrDefaultAsync(row => row.Id == Id, cancellationToken);

        return project is not null
            ? Ok(project)
            : Error(new ProjectNotFound(Id));
    }
}
```

`FirstOrDefaultAsync` returns `null` when no row matches, so the step returns `ProjectNotFound`.

This step is a record class rather than a struct because the lambda in the query reads `Id`. The next section explains why.

# Choose a record struct or a record class

Use a `readonly partial record struct` for a small leaf step and a `sealed partial record` (a record class) as soon as a lambda reads one of the step's inputs.

A database query might contain a lambda like `row => row.Id == Id`. The `Id` on the right is an input of the step. C# does not allow a lambda in a struct to read that input (compiler error `CS1673`).

For the same reason, prefer a record class for operations that combine steps, since their lambdas often read inputs too.

Either way, the record must be `partial` because Foam generates the rest of the type ([FOAM101](./diagnostics/foam101.md)). `Execute` must be `private` so that nobody can call it without going through Foam ([FOAM209](./diagnostics/foam209.md)).

# Use more than one service

`Execute` can take as many services as the step needs, each as its own parameter.

This step sends an email about a renamed project and logs it:

```csharp
[Step]
public readonly partial record struct SendRenameMail(Project Project)
{
    private async ValueTask Execute(
        ProjectMailer mailer,
        ILogger<SendRenameMail> logger,
        CancellationToken cancellationToken)
    {
        await mailer.SendRenamedAsync(Project, cancellationToken);
        logger.LogInformation("Sent mail for {Id}", Project.Id);
    }
}
```

The caller still writes `SendRenameMail(project)`, even if the step needs another service later.

If a service is not registered, the step throws an `InvalidOperationException` when it runs. You can catch missing registrations earlier by enabling [checking at startup](./running-steps.md#check-services-at-startup).

# Combine steps in an operation

The `Execute` method of an operation returns an `IStep<T>`. It can describe which steps to run or use the answer to a [check](./conditions/index.md#write-the-check) to choose between success and an error.

Here, `NotifyRename` loads a project with `FetchProject` and passes it to `SendRenameMail`, which sends an email:

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record NotifyRename(int Id)
{
    private IStep<Unit> Execute()
        => from project in FetchProject(Id)
           from sent in SendRenameMail(project)
           select sent;
}
```

</Linq>
<Fluent>

```csharp
[Step]
public sealed partial record NotifyRename(int Id)
{
    private IStep<Unit> Execute()
        => FetchProject(Id)
            .Then(project => SendRenameMail(project));
}
```

</Fluent>
</SyntaxTabs>

The second `from` includes the mail step in the operation. Since the step returns no value, `sent` holds a `Unit`. You can also end the query with `select SendRenameMail(project)`. A `select` that holds a step runs it and returns its value.

The `Execute` method of an operation cannot take a service or a cancellation token and cannot be `async` ([FOAM103](./diagnostics/foam103.md)). Work that needs them belongs in a leaf.

Do not run a step from inside another step. In an operation, calling the executor fails the build ([FOAM207](./diagnostics/foam207.md)). In a leaf, taking `IStepExecutor` as a service and running a step with it compiles, but it hides that step and its errors from Foam. [Combine the steps](./composition/index.md) in an operation instead.

# Write a step as a private method

A private method of an operation can be a step of its own. This example keeps the write inside `RenameProject` while reusing the lookup and the permission check.

`GetProjectById` loads the project. `CanWrite` checks that it's writable. Only then does `Rename` save the new name. If the name is blank, it returns `NameRequired` without saving:

```csharp
public sealed record NameRequired;

[Step]
public sealed partial record RenameProject(int Id, string Name)
{
    private IStep<Project> Execute()
        => from project in GetProjectById(Id)
           where CanWrite(project)
           select Rename(project);

    private IStep<Project> Rename([Requires<Writable>] Project project)
        => Step((ProjectStore store) =>
        {
            if (string.IsNullOrWhiteSpace(Name))
            {
                return Error(new NameRequired());
            }

            var renamed = project with { Name = Name };
            store.Save(renamed);
            return Ok(renamed);
        });
}
```

The method takes the step's inputs. Here `[Requires<Writable>]` tells Foam to check that the operation established `Writable` for the project it passes to `Rename`. Write `Step(...)` as the whole body of the method.

The lambda takes the services, just like a leaf's `Execute` method. Here it takes `ProjectStore` and reads `Name` directly from the operation. It can also take a `[Scoped]` resource, a `CancellationToken` or a `StepContext`.

Foam checks the private step's conditions and scope and includes its services and errors in the plan. `IStep<Project>` tells you what `Rename` returns on success. The caller sees `NameRequired` alongside the errors from the lookup and the check in `RenameProject.Error`:

```csharp
private static string Describe(Projects.RenameProject.Error error)
    => error switch
    {
        ProjectNotFound => "Project not found",
        AccessDenied => "Project is read-only",
        NameRequired => "Enter a project name"
    };
```

Use a private method for work that only this operation does. Declare a `[Step]` record if another operation needs the step or if a test replaces it. Call the private step directly in `Execute`. You can't pass it on as a value, in a list or through a delegate ([FOAM231](./diagnostics/foam231.md)).

## Write the lambda

Use a record class for the operation if the lambda reads its inputs. In a record struct, C# reports CS1673. If an input is named `Step`, write `Flow.Step(...)`.

- For `IStep<Unit>`, use braces to discard a return value: `Step((ProjectStore store) => { store.Add(project); })`. Without braces, C# uses the value returned by `Add` and reports CS0266.
- In an `async` lambda with several `return` statements, pair `return Error(...);` with `return Ok(project);`. C# doesn't infer the result type from a plain `return project;` and an error.
- If the lambda returns only an error or the literal `null`, write its return type explicitly: `Step(Result<int> () => Error(new NameRequired()))` or `Step(string? () => null)`.
- If the method returns `IStep<IReadOnlyList<Project>>` but the lambda returns `List<Project>`, C# reports CS0266. Name the interface on the lambda: `Step(IReadOnlyList<Project> (ProjectStore store) => store.All())`. For `Task<List<Project>>`, use `Step(async Task<IReadOnlyList<Project>> (ProjectStore store) => await store.AllAsync())`.
