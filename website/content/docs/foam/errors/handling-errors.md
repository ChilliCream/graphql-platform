---
title: "OrElse, MapError and Validate"
description: "Run another Foam step after an expected error, replace the error, or collect the errors of several steps."
---

By default, the first expected error stops an operation and goes to the caller. `OrElse` runs another step instead, `MapError` replaces the error, and `Validate` collects the errors of several steps.

# OrElse

With `OrElse`, you choose which expected errors of a step lead to another step. An import, for example, may need to load a project if it already exists or create it if it does not:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
    .OrElse(error => error switch
    {
        ProjectNotFound missing => Projects.Write.Create(missing.Id),
        _ => error
    })
select project
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .OrElse(error => error switch
    {
        ProjectNotFound missing => Projects.Write.Create(missing.Id),
        _ => error
    })
```

</Fluent>
</SyntaxTabs>

The switch returns the `Projects.Write.Create` step, which the executor then runs as part of the operation. Both steps must produce a value of the same type, here a `Project`, so the rest of the operation can continue with either result.

The last arm of the switch, `_ => error`, passes every other expected error on unchanged.

The caller no longer needs to handle `ProjectNotFound` from the lookup, but it must handle any expected errors that `Projects.Write.Create` itself can return.

<FoamVisual name="orelse" caption="Projects.Write.Create only runs when the project is missing." />

To try the same step again, use [`Retry`](./retry.md).

## Handle only the error you mean

`OrElse` also accepts a step directly, without a `switch`, and runs it after every expected error. Foam warns about this shorter form:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id) // FOAM304
    .OrElse(Projects.Write.Create(Id))
select project
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id) // FOAM304
    .OrElse(Projects.Write.Create(Id))
```

</Fluent>
</SyntaxTabs>

If `Projects.GetById` later also returns `AccessDenied`, the operation will try to create the project even when the user does not have permission to access it.

For this reason, Foam reports the build warning [FOAM304](../diagnostics/foam304.md) even when `ProjectNotFound` is the only expected error of the lookup today.

Keep the `switch` with the `_ => error` arm, so that any new expected error reaches the caller until you decide how to handle it.

If you leave out that arm, the switch has to cover every expected error. This operation can return `AccessDenied` as well, so the build fails with [FOAM310](../diagnostics/foam310.md):

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanWrite(project))
    .OrElse(error => error switch // FOAM310
    {
        ProjectNotFound missing => Projects.Write.Create(missing.Id)
    })
```

# MapError

`MapError` lets you replace the expected errors you choose with other errors. The operation still fails, but the caller receives a different error.

The following operation renames a project. Returning `AccessDenied` would tell the caller that a read-only project exists, which you may not want to reveal. The operation reports the project as missing instead by returning `ProjectNotFound`:

<SyntaxTabs>
<Linq>

```csharp
(from project in Projects.GetById(Id)
 where Projects.CanWrite(project)
 from renamed in Projects.Write.Rename(project, Name)
 select renamed)
    .MapError(error => error switch
    {
        AccessDenied denied => new ProjectNotFound(denied.Id),
        _ => error
    })
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanWrite(project))
    .Then(project => Projects.Write.Rename(project, Name))
    .MapError(error => error switch
    {
        AccessDenied denied => new ProjectNotFound(denied.Id),
        _ => error
    })
```

</Fluent>
</SyntaxTabs>

`MapError` comes after the whole operation because `AccessDenied` comes from the `Projects.CanWrite` check. In the LINQ version, the parentheses around the query make `MapError` apply to the whole operation.

Inside `MapError`, you return the new error itself. There is no need to wrap it in `Error(...)`.

`MapError` can change an error, but it cannot run another step. Use [`OrElse`](#orelse) for that. If one arm of an `OrElse` only replaces the error while the others run a step, that arm returns `Error(new ProjectNotFound(denied.Id))`.

# Validate

An operation normally stops at the first expected error. `Validate` runs all its steps and collects their errors instead. This way, a user who enters both an invalid name and an invalid email address learns about both problems at once.

The steps have to be independent, so none of them can use the result of another. The `Projects.CanUseName` step checks that the name is at least three characters long:

```csharp
public sealed record NameTooShort(int Minimum);

public static partial class Projects
{
    [Step]
    public readonly partial record struct CanUseName(string Name)
    {
        private Result<Unit> Execute()
            => Name.Length >= 3
                ? Ok()
                : Error(new NameTooShort(3));
    }
}
```

The `Projects.CanUseEmail` step is written in the same way. It checks `Owner`, the email address of the owner, and returns `InvalidEmail` when the text is not an email address.

The `NewProject` operation runs both checks and then saves the new project with `Projects.Write.Add`:

<SyntaxTabs>
<Linq>

```csharp
from _ in Validate(Projects.CanUseName(Name), Projects.CanUseEmail(Owner))
from project in Projects.Write.Add(Name, Owner)
select project
```

</Linq>
<Fluent>

```csharp
Validate(Projects.CanUseName(Name), Projects.CanUseEmail(Owner))
    .Then((_, _) => Projects.Write.Add(Name, Owner))
```

</Fluent>
</SyntaxTabs>

`Validate` accepts two to eight steps and runs them one after the other, in the order you write them. If at least one of the checks fails, `Projects.Write.Add` does not run.

When the steps in `Validate` return values, the next step receives all of them, as in `.Then((name, email) => ...)`.

## Read the collected errors

The caller gets a single `ValidationFailed` that holds all the errors, even when only one check failed. Its `Errors` list contains the errors in the order of the checks.

This example runs `NewProject` and uses `Describe` to turn each collected error into a message for the user:

```csharp
var message = await executor.ExecuteAsync(
    new NewProject(name, owner), ct) switch
{
    Project project => $"Created {project.Name}",
    ValidationFailed failed => string.Join(
        ", ", failed.Errors.Select(Describe))
};

static string Describe(object error) => error switch
{
    NameTooShort name => $"Use at least {name.Minimum} characters",
    InvalidEmail email => $"'{email.Text}' is not an email",
    _ => "Unknown error"
};
```

With `Ab` as the name and `ada` as the owner, `message` contains:

```text wrap
Use at least 3 characters, 'ada' is not an email
```

The first switch needs no default case because Foam knows that `NewProject` returns either a `Project` or a `ValidationFailed`. In the switch in `Describe`, however, each error is of type `object`, so the compiler cannot tell you which types of error you have missed. When you add a check to `Validate`, add its error to `Describe` as well.

## Handle errors inside or after Validate

An `OrElse` attached to `Projects.CanUseEmail` inside `Validate` receives an `InvalidEmail`. An `OrElse` attached after `Validate` receives a single `ValidationFailed` containing all the errors. The same applies to `MapError` and `Retry`.

When one `Validate` is inside another, the errors of the inner group join the list of the outer one. To keep them together, replace the `ValidationFailed` of the inner group with an error of your own, such as `record ContactRejected(ImmutableArray<object> Errors)`:

```csharp
Validate(Projects.CanUseName(Contact), Projects.CanUseEmail(Owner))
    .MapError(error => error switch
    {
        ValidationFailed failed => new ContactRejected(failed.Errors),
        _ => error
    })
```

If you return the collected errors over HTTP, `System.Text.Json` writes each one by its run-time type, without the name of that type. With a source-generated `JsonSerializerContext`, register every error type with `[JsonSerializable]`.

## When a check throws

An exception also ends `Validate` immediately. Unlike an expected error, it stops the remaining checks from running, and any errors collected so far are lost.
