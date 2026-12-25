---
title: "Conditions"
description: "Make a Foam step require a condition, such as a writable project, and let the build fail when an operation does not establish it."
---

A **condition** is something that must be true about a value before a step may use it. For example, a project must be writable before a step changes its name.

This page adds that condition to the rename example from [Your First Step](../first-step.md). There, the operation `RenameProject` loads a project with `GetProjectById` and saves its new name with `Rename`, even if the project is read-only.

With a condition, `Rename` requires a writable project. The build fails if `RenameProject` passes the project from `GetProjectById` to `Rename` without running a step such as `CanWrite` in between.

Foam checks at build time that the check is there. Your own code still decides at run time who may write to the project.

# Write the check

A check in Foam is an ordinary step that returns an error when the answer is no.

The `CanWrite` step succeeds when the project is writable and returns an `AccessDenied` error when it is read-only:

```csharp
public sealed record AccessDenied(int Id);

public sealed class Writable;

[Step]
public readonly partial record struct CanWrite([Proves<Writable>] Project Project)
{
    private Result<Unit> Execute()
        => Project.Writable
            ? Ok()
            : Error(new AccessDenied(Project.Id));
}
```

The `[Proves<Writable>]` attribute on the input declares a postcondition: when `CanWrite` succeeds, the project it received is writable. The attribute only states the promise. The code in `Execute` has to do the actual check.

The empty class `Writable` is a type you define to give the condition a name, while the `Project.Writable` property is a `bool` that holds the actual value.

A successful check has nothing to return. `Unit` is the type that represents the absence of a value, so the step returns `Result<Unit>` and calls `Ok()` without passing a value.

# Ask for the check

Adding `[Pre<Writable>]` to an input makes `Writable` a precondition of the step, something that must be true of that input before the step runs.

In the `Rename` step below, only the attribute is new.

```csharp
[Step]
public readonly partial record struct Rename(
    [Pre<Writable>] Project Project, string Name)
{
    private Project Execute(ProjectStore store)
    {
        var updated = Project with { Name = Name };
        store.Save(updated);
        return updated;
    }
}
```

An operation that uses `Rename` must first establish `Writable` for the project it passes in. The following operation passes the project straight from the lookup to `Rename`, without any step having promised `Writable` for it.

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
from renamed in Rename(project, Name) // FOAM401
select renamed
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Then(project => Rename(project, Name)) // FOAM401
```

</Fluent>
</SyntaxTabs>

Foam reports a build error:

```text wrap
error FOAM401: 'Rename(project, Name)' requires 'Writable' on input 'Project' with value 'project'.
```

In the [FOAM401](../diagnostics/foam401.md) error message, `Project` is the name of the input of `Rename`, while `project` is the variable passed to it in the operation.

Foam checks preconditions only within an operation, where it can see which steps run before `Rename`. The call `executor.ExecuteAsync(Rename(project, name))` therefore builds and runs without checking the precondition. Your application should instead run the whole operation with `executor.ExecuteAsync(RenameProject(id, name))`.

# Run the check before the write

Run `CanWrite` between the lookup and the write, on the same project that you pass to `Rename`. With the check in place, the operation builds again:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
where CanWrite(project)
from renamed in Rename(project, Name)
select renamed
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => CanWrite(project))
    .Then(project => Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

In a normal LINQ query, `where` filters items out. In Foam, `where` runs a step that can fail, as does `Do` in method syntax. If `CanWrite` returns `AccessDenied`, the operation stops without running `Rename`, and the caller receives `AccessDenied`. If the check succeeds, the same project continues to `Rename`.

<FoamVisual name="then" caption="Pick an outcome and press Next to see which steps run and what the caller gets." />

In the code from [Your First Step](../first-step.md), the switch over the result in `Program.cs` now needs an arm such as `AccessDenied => "Read-only project"`.

# What the build cannot tell you

A successful build tells you that a step has promised a condition, not that the promise is correct. If `CanWrite` allows a read-only project by mistake, `RenameProject` still builds. Test `CanWrite` as you would any other code.

Foam also cannot tell whether another request changes the stored project between the check and the write. The code that saves the project must handle such changes. One way to do this is to save only if the stored version still matches the version that was loaded. If the versions differ, return an expected error.

# Require several conditions

An input can require several conditions, listed in one pair of square brackets. Keeping conditions separate lets another step require only the one it needs.

In this example, `Publish` requires a project to be writable and have a name. `CanWrite` establishes `Writable`, while `CanPublish` establishes `Complete` by checking only the project's name. To keep the example short, `Publish` only saves the project.

```csharp
public sealed class Complete;

public sealed record NameMissing(int Id);

[Step]
public readonly partial record struct CanPublish(
    [Proves<Complete>] Project Project)
{
    private Result<Unit> Execute()
        => Project.Name.Length > 0
            ? Ok()
            : Error(new NameMissing(Project.Id));
}

[Step]
public readonly partial record struct Publish(
    [Pre<Writable>, Pre<Complete>] Project Project)
{
    private Project Execute(ProjectStore store)
    {
        store.Save(Project);
        return Project;
    }
}
```

The operation runs both checks on the same project:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
where CanWrite(project)
where CanPublish(project)
from published in Publish(project)
select published
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => CanWrite(project))
    .Do(project => CanPublish(project))
    .Then(project => Publish(project))
```

</Fluent>
</SyntaxTabs>

If either condition is missing, the build fails. At run time, the first check that fails stops the operation before `Publish` can run.

## Report every failed check

`Validate` runs several checks in order and collects their expected errors, so the caller learns about all of them at once.

In this example, the checks are grouped so that the caller can find out both that the project is not writable and that it has no name.

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
from _ in Validate(CanWrite(project), CanPublish(project))
from published in Publish(project)
select published
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Then(project => Validate(CanWrite(project), CanPublish(project))
        .Then((_, _) => Publish(project)))
```

</Fluent>
</SyntaxTabs>

If any of the checks return expected errors, the caller receives them together in a single `ValidationFailed`, and `Publish` does not run. But if a check throws an exception, the operation stops immediately and the caller receives the exception instead.

`Validate` returns one empty value for each check, which `_` and `(_, _)` ignore.

After `Validate`, `Publish` can rely on both `Writable` and `Complete` because it runs only if both checks have succeeded. A step inside `Validate` cannot rely on a condition from an earlier check in the same group, because that check may have failed.

# Promise a condition on a return value

A step can also promise a condition about the value it returns by putting `[return: Proves<...>]` on its `Execute` method.

In this example, `CreateDraft` creates and saves a project that is always writable. It sets the writable flag itself, so it can promise `Writable` on the returned project without a separate check.

```csharp
[Step]
public readonly partial record struct CreateDraft(int Id)
{
    [return: Proves<Writable>]
    private Project Execute(ProjectStore store)
    {
        var draft = new Project(Id, "Draft", true);
        store.Save(draft);
        return draft;
    }
}
```

An operation can now pass the draft directly to `Rename` without calling `CanWrite`:

<SyntaxTabs>
<Linq>

```csharp
from draft in CreateDraft(Id)
from renamed in Rename(draft, Name)
select renamed
```

</Linq>
<Fluent>

```csharp
CreateDraft(Id)
    .Then(draft => Rename(draft, Name))
```

</Fluent>
</SyntaxTabs>

The promise covers only `Writable`. If another step requires `Complete`, for example, that condition still needs to be established for the draft.

Foam trusts the promise of a step that does work itself, so test that the step keeps it.

An operation needs no `[return: Post<...>]` attribute, because Foam works out from its steps which conditions hold for the value it returns. If an operation loads a project, checks that it is writable and returns it, the calling operation can pass that project to `Rename` without checking it again.

# Special cases

- [Losing a Condition](./losing-a-condition.md) lists what makes Foam ask for a check again, such as loading the project a second time.
- [Branches and Loops](./branches-and-loops.md) shows where to put the check when you use `?:`, `ForEach` or `WhenAll`.
