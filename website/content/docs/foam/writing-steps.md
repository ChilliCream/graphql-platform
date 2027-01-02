---
title: "Writing Steps"
description: "What a Foam step can take and return, and how to call a database or an HTTP service from it."
---

A Foam step either does work itself (a **leaf**) or describes a plan (an **operation**). This page shows how to declare a step and choose its inputs and return type.

Declare a `partial` record, mark it with `[Step]` and give it a private `Execute` method. In a leaf, `Execute` can use ordinary C# statements and `await` to query a database or call an HTTP service.

The values the caller chooses, such as an ID, are parameters of the record. The services the step needs from your application, such as a store or an HTTP client, are parameters of `Execute`. Foam supplies these services when the step runs, so the caller only needs to know which inputs to pass.

# Group the steps of an entity

Put shared steps that work with one entity in a `partial` class named after it. For example, `Projects.GetById(id)` creates a lookup. Group the steps that change a project in a nested `Write` class, so you can call `Projects.Write.Rename(project, name)`.

Use one namespace for operations and groups, such as `ProjectTracker`, not the name of an entity. C# can otherwise read `Projects` as a namespace instead of the group. Give nested groups names that don't hide a top-level group you use. The same applies to groups you import from another project.

The group can be `static`, but it doesn't have to be. Make each containing class `partial` so you can split the group across files in the same project. Give each step a distinct name. A nested step is private by default. Use `private` for a step that only the group calls, `internal` for one shared in the project and `public` for one shared with other projects.

Keep commands and queries such as `RenameProject` outside the group. Create them with `new RenameProject(id, name)`, even when another operation calls them.

For example, several steps in `Projects` share a private lookup, `GetDisplayName`. The dictionary `names` holds a display name for each project. Create the private step with `new` inside the group:

```csharp
public static partial class Projects
{
    [Step]
    public sealed partial record GetName(int Id)
    {
        private IStep<string> Execute()
            => Projects.GetById(Id).Then(project => new GetDisplayName(project));
    }

    [Step]
    private readonly partial record struct GetDisplayName(Project Project)
    {
        private string Execute(IReadOnlyDictionary<Project, string> names)
            => names[Project];
    }
}
```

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
public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Delete(int Id)
        {
            private Result<Unit> Execute(ProjectStore store)
                => store.Remove(Id)
                    ? Ok()
                    : Error(new ProjectNotFound(Id));
        }
    }
}
```

For asynchronous work, wrap the type from the table in `ValueTask<...>` or `Task<...>`, for example `ValueTask<Result<Project>>`. In place of `void`, use `ValueTask` or `Task` without a type argument.

## Return Ok and Error directly

When a leaf returns a `Result<T>`, return `Ok(...)`, `Error(...)`, or the result of a private `Result<T>` method declared on the same record. Foam follows those return paths at build time to determine which errors the step can return to its caller.

This version of `Projects.Write.Delete` calls `Remove`. `ProjectNotFound` is still part of the step's error type:

```csharp
public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Delete(int Id)
        {
            private Result<Unit> Execute(ProjectStore store)
                => Remove(store, Id);

            private static Result<Unit> Remove(ProjectStore store, int id)
                => store.Remove(id)
                    ? Ok()
                    : Error(new ProjectNotFound(id));
        }
    }
}
```

Private `Result<T>` methods can call one another, and their bodies can use statements. They can be in another file of the partial record. A helper can also return an ordinary value, such as a `bool` or a nullable `Project`, for `Execute` to use when choosing an outcome.

Foam does not read results stored in variables or returned by local functions, asynchronous helpers, or methods on other types. Read those results in the step and return each outcome explicitly. Returning a bare value such as `project` instead of `Ok(project)` also produces [FOAM301](./diagnostics/foam301.md).

## Return several kinds of success

A step can succeed in more than one way. If the caller needs to tell the outcomes apart, declare a C# union for them and use it as the value of the step:

```csharp
public sealed record Assigned;
public sealed record AlreadyAssigned;

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Assign(bool AlreadyMember)
        {
            public union Success(Assigned, AlreadyAssigned);

            private Result<Success> Execute()
                => AlreadyMember
                    ? Ok<Success>(new AlreadyAssigned())
                    : Ok<Success>(new Assigned());
        }
    }
}
```

An operation that calls `Projects.Write.Assign` receives a `Projects.Write.Assign.Success` and can use a `switch` to handle the two cases.

# Call an HTTP service

Keep the HTTP details in a class of your own and let the step decide what the answer means to its caller. `ProjectApi` is a class you write to wrap `HttpClient`. Its `FindAsync` method returns the project or `null` if the project does not exist.

`Projects.Fetch` turns that `null` into `ProjectNotFound`:

```csharp
public static partial class Projects
{
    [Step]
    public readonly partial record struct Fetch(int Id)
    {
        private async ValueTask<Result<Project>> Execute(
            ProjectApi api, CancellationToken cancellationToken)
            => await api.FindAsync(Id, cancellationToken) is { } project
                ? Ok(project)
                : Error(new ProjectNotFound(Id));
    }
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
public static partial class Projects
{
    [Step]
    public sealed partial record GetStoredById(int Id)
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
public static partial class Projects
{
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
}
```

The caller still writes `Projects.SendRenameMail(project)`, even if the step needs another service later. To pass the call to `Then`, [use a lambda](./composition/then-do-map.md#then).

If a service is not registered, the step throws an `InvalidOperationException` when it runs. You can catch missing registrations earlier by enabling [checking at startup](./running-steps.md#check-services-at-startup).

# Combine steps in an operation

The `Execute` method of an operation returns an `IStep<T>`. It can describe which steps to run or use the answer to a [check](./conditions/index.md#write-the-check) to choose between success and an error.

Here, `NotifyRename` loads a project with `Projects.Fetch` and passes it to `Projects.SendRenameMail`, which sends an email:

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record NotifyRename(int Id)
{
    private IStep<Unit> Execute()
        => from project in Projects.Fetch(Id)
           from sent in Projects.SendRenameMail(project)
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
        => Projects.Fetch(Id)
            .Then(project => Projects.SendRenameMail(project));
}
```

</Fluent>
</SyntaxTabs>

The second `from` includes the mail step in the operation. Since the step returns no value, `sent` holds a `Unit`. You can also end the query with `select Projects.SendRenameMail(project)`. A `select` that holds a step runs it and returns its value.

The `Execute` method of an operation cannot take a service or a cancellation token and cannot be `async` ([FOAM103](./diagnostics/foam103.md)). Work that needs them belongs in a leaf.

Do not run a step from inside another step. In an operation, calling the executor fails the build ([FOAM207](./diagnostics/foam207.md)). In a leaf, taking `IStepExecutor` as a service and running a step with it compiles, but it hides that step and its errors from Foam. [Combine the steps](./composition/index.md) in an operation instead.

# Name a part with a private method

A private method on the operation's record gives a name to a calculation or a part of the plan. Use it when the name makes `Execute` easier to read and no other operation needs that code.

| The code                               | Write                                     |
| -------------------------------------- | ----------------------------------------- |
| Used by one operation, only computes   | a private method that returns `Result<T>` |
| Used by one operation, calls steps     | a private method that returns `IStep<T>`  |
| Used by one operation, needs a service | a private `[Step]` inside the operation   |
| Shared by several operations           | a `[Step]` in the group                   |

## Calculate a value or return an error

A private `Result<T>` method is plain C#. It can use statements. Here `ParseId` reads the operation's input and returns either a number or an error. The plan calls it before looking up the project.

<SyntaxTabs>
<Linq>

```csharp
public sealed record InvalidProjectId(string Text);

[Step]
public sealed partial record GetProject(string Text)
{
    private IStep<Project> Execute()
        => from id in ParseId()
           select Projects.GetById(id);

    private Result<int> ParseId()
    {
        if (!int.TryParse(Text, out var id))
        {
            return Error(new InvalidProjectId(Text));
        }

        return Ok(id);
    }
}
```

</Linq>
<Fluent>

```csharp
public sealed record InvalidProjectId(string Text);

[Step]
public sealed partial record GetProject(string Text)
{
    private IStep<Project> Execute()
        => ParseId().Then(id => Projects.GetById(id));

    private Result<int> ParseId()
    {
        if (!int.TryParse(Text, out var id))
        {
            return Error(new InvalidProjectId(Text));
        }

        return Ok(id);
    }
}
```

</Fluent>
</SyntaxTabs>

Foam reads the `Error(...)` calls in the method, so `InvalidProjectId` is one of the operation's errors. Use `from` to run the result: the plan continues with the number or stops with the error. A `let` would keep the `Result<int>` as data instead, which Foam rejects here ([FOAM214](./diagnostics/foam214.md)).

## Combine steps

A private `IStep<T>` method names part of the plan. Its body is one expression, just like `Execute`. Here `CanRename` checks write access and the length of the new name. `Projects.CanWrite` proves `Writable` for the project passed to `CanRename`, so `Execute` can pass that same project to `Projects.Write.Rename`.

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record RenameById(int Id, string Name)
{
    private IStep<Project> Execute()
        => from project in Projects.GetById(Id)
           where CanRename(project)
           select Projects.Write.Rename(project, Name);

    private IStep<Unit> CanRename(Project project)
        => from _ in Projects.CanWrite(project)
           select Projects.CheckName(Name);
}
```

</Linq>
<Fluent>

```csharp
[Step]
public sealed partial record RenameById(int Id, string Name)
{
    private IStep<Project> Execute()
        => Projects.GetById(Id)
            .Do(project => CanRename(project))
            .Then(project => Projects.Write.Rename(project, Name));

    private IStep<Unit> CanRename(Project project)
        => Projects.CanWrite(project)
            .Then(_ => Projects.CheckName(Name));
}
```

</Fluent>
</SyntaxTabs>

Foam treats the body of a private `IStep<T>` method as if it stood at the call. Checks before the call count inside, and checks inside count after it.

The same scope is available inside the method. You don't declare conditions on the method. A private `Result<T>` method cannot prove a condition or call steps. For either kind of method, put work that needs a service or `await` in a leaf.

A private `IStep<T>` method has these limits:

- You can call it only as part of the plan ([FOAM231](./diagnostics/foam231.md)).
- It cannot call itself, even through another private method.
- It cannot call the operation itself. Write that call in `Execute`. See [Recursion](./composition/for-each.md#recursion).

# Keep a lookup inside the operation

If a lookup needs a service and only one operation uses it, declare the step inside that operation. It must be `private`. Create it with `new`.

Here only users who can edit a project may see its draft name. Declare `Writable` outside the `Projects` group so the private step can name it. `FindDraftName` takes a dictionary of draft names by project ID as a service. It returns `null` if there is no draft.

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record PreviewRename(int Id)
{
    private IStep<string?> Execute()
        => from project in Projects.GetById(Id)
           where Projects.CanWrite(project)
           select new FindDraftName(project);

    [Step]
    private sealed partial record FindDraftName([Requires<Writable>] Project Project)
    {
        private string? Execute(IReadOnlyDictionary<int, string> drafts)
            => drafts.GetValueOrDefault(Project.Id);
    }
}
```

</Linq>
<Fluent>

```csharp
[Step]
public sealed partial record PreviewRename(int Id)
{
    private IStep<string?> Execute()
        => Projects.GetById(Id)
            .Do(project => Projects.CanWrite(project))
            .Then(project => new FindDraftName(project));

    [Step]
    private sealed partial record FindDraftName([Requires<Writable>] Project Project)
    {
        private string? Execute(IReadOnlyDictionary<int, string> drafts)
            => drafts.GetValueOrDefault(Project.Id);
    }
}
```

</Fluent>
</SyntaxTabs>

The private step has its own span in a trace. Foam checks its requirements like those of any other step. Without `Projects.CanWrite(project)`, the build fails because `[Requires<Writable>]` asks for that check on the same project.

`[Requires<TransactionScope>]` on the operation does not apply to its private step. If the private step calls work that requires the scope, [declare the requirement](./wrapping-steps.md#require-a-scope) on that step too or the build reports [FOAM501](./diagnostics/foam501.md). On a group such as `Write`, the attribute applies to both the operation and the private step.
