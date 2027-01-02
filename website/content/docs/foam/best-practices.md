---
title: "Best Practices"
description: "How to split a handler into Foam steps, name and combine them, and handle their errors, with examples of what to do and what to avoid."
---

A Foam step does one job, such as loading a project or checking a permission. This page shows how to split a handler into steps, name and combine them, and handle their errors.

The examples use a small app that manages projects. Each project has an ID, a name and a flag indicating whether it can be changed.

"Don't" examples show what to avoid, and "Do" examples show what to do instead. Where an example has a LINQ and a Fluent form, both express the same logic.

# Split a handler into steps

When renaming a project, make the lookup, the permission check and the write three separate steps so that other code can use each one. Archiving a project needs the same lookup and check as renaming it, while displaying a project needs only the lookup.

A leaf does the work itself, while an operation (also called a composition) combines steps.

Group shared steps by entity. `Projects.GetById(id)` creates a lookup and `Projects.Write.Rename(project, name)` creates a write. Keep commands and queries outside the group. Create them with `new`, as in `new RenameProject(id, name)`. An executor runs them.

Put operations and groups in one namespace, such as `ProjectTracker`. A namespace named `Projects` can hide the group. Use folders for entities instead. Every containing class must be `partial`. A group can be static, and you can split it across files in the same project. Give each step in a group a distinct name.

To keep the examples short, most of them show only the expression that an operation returns from `Execute`.

<Dont title="Puts the lookup, the check, and the write in one step">

```csharp
public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct RenameById(int Id, string Name)
        {
            private Result<Project> Execute(ProjectStore store)
            {
                if (store.Find(Id) is not { } project)
                {
                    return Error(new ProjectNotFound(Id));
                }

                if (!project.Writable)
                {
                    return Error(new AccessDenied(Id));
                }

                var updated = project with { Name = Name };
                store.Save(updated);
                return Ok(updated);
            }
        }
    }
}
```

</Dont>
<Do title="Uses a separate step for each part">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.CanWrite(project)
select Projects.Write.Rename(project, Name)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanWrite(project))
    .Then(project => Projects.Write.Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

</Do>

Both `where` and `Do` run `Projects.CanWrite` and keep the project for the next step. If `Projects.CanWrite` returns `AccessDenied`, the operation stops before `Projects.Write.Rename`. See [Conditions](./conditions/index.md#write-the-check).

## Keep the check out of the lookup

A lookup should only find the project. If the lookup also checks permissions, every new way of finding a project would have to include the same check.

Both examples archive a project found by its slug, the readable name in a URL, such as `launch-website`.

<DoDont>
<Dont title="Hides the check inside the lookup">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetWritableBySlug(Slug)
select Projects.Write.Archive(project)
```

</Linq>
<Fluent>

```csharp
Projects.GetWritableBySlug(Slug)
    .Then(project => Projects.Write.Archive(project))
```

</Fluent>
</SyntaxTabs>

</Dont>
<Do title="Keeps the check beside the write">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetBySlug(Slug)
where Projects.CanWrite(project)
select Projects.Write.Archive(project)
```

</Linq>
<Fluent>

```csharp
Projects.GetBySlug(Slug)
    .Do(project => Projects.CanWrite(project))
    .Then(project => Projects.Write.Archive(project))
```

</Fluent>
</SyntaxTabs>

</Do>
</DoDont>

## Make a lookup ask for its check

A lookup can [ask for a check on its result](./conditions/index.md#ask-for-a-check-on-a-result) without running it. If most operations that load a task check permission on that task, put `[return: Requires<Authorized>]` on `Execute` of `ProjectTasks.GetById`. Now a query that forgets the check fails to build, even if it returns only the task's title.

Choose based on what the operations check, not on the kind of record they load:

| The lookup                                                                                                       | Write                                                              |
| ---------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------ |
| Loads a record, and most operations that call it check the permission on that record                             | `[return: Requires<Authorized>]` on `Execute`                      |
| Loads a record that belongs to one that was already checked                                                      | Take the checked record as an input, with `[Requires<Authorized>]` |
| Loads a record that operations use only for context, such as the signed-in user, or data that everybody may read | nothing                                                            |

Start with one lookup, build and read the [FOAM411](./diagnostics/foam411.md) reports. If most of the operations in those reports check another record, take the attribute off again. Don't add a second check at run time just to satisfy the build.

For example, if permission to read a project covers its owner's name, pass the project to the lookup, not just its ID. Here `readableProjects` holds the IDs the user may read, and `owners` holds the owner's name for each project ID:

```csharp
public sealed class Authorized;
public sealed class Readable;

public static partial class Projects
{
    [Step]
    public readonly partial record struct CanRead(
        [Proves<Readable>, Proves<Authorized>] Project Project)
    {
        private Result<Unit> Execute(IReadOnlySet<int> readableProjects)
            => readableProjects.Contains(Project.Id)
                ? Ok()
                : Error(new AccessDenied(Project.Id));
    }
}

public static partial class Owners
{
    [Step]
    public readonly partial record struct GetByProject(
        [Requires<Authorized>] Project Project)
    {
        private string Execute(IReadOnlyDictionary<int, string> owners)
            => owners[Project.Id];
    }
}
```

Without a check on `project`, the call to `Owners.GetByProject` fails to build:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
select Owners.GetByProject(project) // FOAM401
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => Owners.GetByProject(project)) // FOAM401
```

</Fluent>
</SyntaxTabs>

Run the project's permission check before the lookup. If it already runs later, move it only if the caller still gets the same errors:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.CanRead(project)
select Owners.GetByProject(project)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanRead(project))
    .Then(project => Owners.GetByProject(project))
```

</Fluent>
</SyntaxTabs>

## Pass the checked project to the write

A write step should take the project that passed the check, rather than its ID.

A [condition](./conditions/index.md#ask-for-the-check) is something that must be true about a value before a step uses it. Here, the project must be writable. Give the condition a name with an empty class, `Writable`, and check the `Project.Writable` property at run time:

```csharp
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

With `[Proves<Writable>]`, Foam trusts a `true` answer from `IsWritable`. With `[Ensures<Writable>]`, Foam verifies that `Projects.CanWrite` succeeds only when the answer is `true` for the project you passed in.

`Projects.Write.RenameById` takes an ID and loads the project again. That costs another read and could give you a different version from the one you checked. Instead, pass the project to `Projects.Write.Rename` and use `[Requires<Writable>]` to ask for the condition on that exact project.

<DoDont>
<Dont title="Loads the project again after the check">

```csharp
public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct RenameById(
            int Id, string Name)
        {
            private Result<Project> Execute(ProjectStore store)
            {
                if (store.Find(Id) is not { } project)
                {
                    return Error(new ProjectNotFound(Id));
                }

                var updated = project with { Name = Name };
                store.Save(updated);
                return Ok(updated);
            }
        }
    }
}
```

</Dont>
<Do title="Writes the same project that passed the check">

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

</Do>
</DoDont>

If any path reaches `Projects.Write.Rename` without establishing `Writable`, the build fails. Leave `Projects.CanWrite` out of `RenameProject` and you get [FOAM401](./diagnostics/foam401.md):

```text wrap
error FOAM401: 'Projects.Write.Rename(project, Name)' requires 'Writable' on input 'Project' with value 'project'.
```

## Return an error from the check, or a bool with When

If a check has its own error, make it an operation like `Projects.CanWrite`. Its `Execute` returns `IStep<Unit>` and turns `false` into `AccessDenied`. If each caller needs to decide, return a `bool` from a leaf and [use `When = true`](./conditions/index.md#let-the-caller-decide-with-when) to say which answer proves the condition.

Here `Projects.HasWriteAccess` proves `Writable` only when it answers `true`:

```csharp
public static partial class Projects
{
    [Step]
    public readonly partial record struct HasWriteAccess(
        [Proves<Writable>(When = true)] Project Project)
    {
        private bool Execute() => Project.Writable;
    }
}
```

Both versions below build and prevent a write to a read-only project. But if every caller turns `false` into `AccessDenied`, each operation has to repeat that decision. Let `Projects.CanWrite` return the error in one place instead.

<DoDont>
<Dont title="Repeats the same error in every operation">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
from allowed in Projects.HasWriteAccess(project)
where allowed
    ? Ok()
    : Error(new AccessDenied(project.Id))
select Projects.Write.Rename(project, Name)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.HasWriteAccess(project)
        .Then(allowed => allowed
            ? Ok()
            : Error(new AccessDenied(project.Id))))
    .Then(project => Projects.Write.Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

</Dont>
<Do title="Returns the error from the check">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.CanWrite(project)
select Projects.Write.Rename(project, Name)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanWrite(project))
    .Then(project => Projects.Write.Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

</Do>
</DoDont>

Return a `bool` when callers handle a denial differently. One might report `AccessDenied`. In this [example](./composition/when-and-switch.md#choose-between-two-steps), the caller returns the project unchanged instead:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
from allowed in Projects.HasWriteAccess(project)
select allowed
    ? Projects.Write.Rename(project, Name)
    : Ok(project)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => Projects.HasWriteAccess(project)
        .Then(allowed => allowed
            ? Projects.Write.Rename(project, Name)
            : Ok(project)))
```

</Fluent>
</SyntaxTabs>

## Run the operation, not one of its steps

Pass `RenameProject` to the executor so that its lookup and permission check run before the write. Passing the guarded `Projects.Write.Rename` step directly is a build error, [FOAM410](./diagnostics/foam410.md).

<DoDont>
<Dont title="Passes the guarded step directly">

```csharp
var result = await executor.ExecuteAsync(
    Projects.Write.Rename(project, name), ct); // FOAM410
```

</Dont>
<Do title="Runs the lookup, the check, and the write">

```csharp
var result = await executor.ExecuteAsync(
    new RenameProject(id, name), ct);
```

</Do>
</DoDont>

Foam can't tell whether `IsWritable` makes the right decision, so [test `Projects.CanWrite`](./testing.md#test-a-check) with a writable project and a read-only one. Foam also cannot know whether the stored project changes between the check and the write.

## Calculate small values without a step

Keep small calculations directly in the operation. Trimming a project name takes one method call, and a step would add another type to read and maintain.

This example trims the name for display, using `let` in LINQ and `Map` in fluent syntax:

<DoDont>
<Dont title="Adds a step for one string method">

```csharp
public static partial class Projects
{
    [Step]
    public readonly partial record struct TrimName(
        string Name)
    {
        private string Execute() => Name.Trim();
    }
}
```

</Dont>
<Do title="Keeps the calculation beside the value">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
let name = project.Name.Trim()
select name
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Map(project => project.Name.Trim())
```

</Fluent>
</SyntaxTabs>

</Do>
</DoDont>

A larger calculation shared by several operations can still be worth its own step.

## Choose a private method, a private step or a shared step

A [private method on the operation](./writing-steps.md#name-a-part-with-a-private-method) gives a few lines of code a name without adding a step to the group. Use `Result<T>` for a calculation that can fail, such as parsing a project ID. Use `IStep<T>` to combine steps, such as checking write access and the length of the new project name.

If a lookup needs a service and only one operation uses it, make it a [private step inside that operation](./writing-steps.md#keep-a-lookup-inside-the-operation). Create it with `new`, as in `new FindDraftName(project)`.

If a second operation needs the same code, move it to a `[Step]` in the group.

# Name your steps

Good names let someone understand an operation without opening each of its steps. The following table shows naming conventions for steps and related types, such as conditions and errors. The compiler does not enforce these conventions.

| Name for                                                                   | <DoLabel />             | <DontLabel />          |
| -------------------------------------------------------------------------- | ----------------------- | ---------------------- |
| An operation: what the user wants                                          | `RenameProject`         | `ProjectRenamer`       |
| A shared lookup: the group, `Get` or `Find`, `By`, the key                 | `Projects.GetById`      | `GetWritableProject`   |
| A call to another service: `Fetch`                                         | `Projects.Fetch`        | `CallProjectApi`       |
| A check that proves a condition: `Can` and a verb                          | `Projects.CanWrite`     | `CheckPermission`      |
| An input check: `Check` and the condition                                  | `Projects.CheckName`    | `CanUseName`           |
| A condition: an adjective                                                  | `Writable`              | `CanWriteMarker`       |
| An error: what happened                                                    | `ProjectNotFound`       | `ProjectNotFoundError` |
| A [wrapper](./wrapping-steps.md), a step around another step: what it adds | `Operators.Transaction` | `StepRunner`           |

Use `Get` when the lookup returns the value or fails with its own error, such as `ProjectNotFound`. Use `Find` when it may return `null`.

Put a shared condition type next to the steps that use it, not in the file of one operation.

Put changes in a nested `Write` group. If every write needs a transaction, put `[Requires<TransactionScope>]` on that group. Put permissions on the inputs of the steps that need them. Keep the condition type private when only this group should decide what proves it.

Do not name an input `Plan`, `Result` or `RunAsync`, or `Error` on a step that can fail. Foam uses these names itself, so the build fails with [FOAM107](./diagnostics/foam107.md).

# Combine steps into operations

An operation is a step too, so you can call it inside another operation instead of repeating its steps. If you copy the steps of `RenameProject`, any check you add later has to be added in both places.

This example renames a project and then sends its owner a message with `Projects.NotifyOwner`:

<DoDont>
<Dont title="Repeats the steps of the rename">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.CanWrite(project)
from renamed in Projects.Write.Rename(project, Name)
from _ in Projects.NotifyOwner(renamed)
select renamed
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanWrite(project))
    .Then(project => Projects.Write.Rename(project, Name))
    .Do(renamed => Projects.NotifyOwner(renamed))
```

</Fluent>
</SyntaxTabs>

</Dont>
<Do title="Calls the rename as one step">

<SyntaxTabs>
<Linq>

```csharp
from renamed in new RenameProject(Id, Name)
from _ in Projects.NotifyOwner(renamed)
select renamed
```

</Linq>
<Fluent>

```csharp
new RenameProject(Id, Name)
    .Do(renamed => Projects.NotifyOwner(renamed))
```

</Fluent>
</SyntaxTabs>

</Do>
</DoDont>

`Projects.NotifyOwner` returns no value. Use `from _ in` for an action whose result you do not need, and keep `where` for checks. In the fluent version, `Do` keeps the renamed project.

If `RenameProject` returns `AccessDenied`, the outer operation ends with that error and `Projects.NotifyOwner` does not run. If `Projects.NotifyOwner` fails, the caller gets that failure, but the rename is already saved and is not undone.

## Answer one question per line

Each line of an operation should answer one question. Combine checks that answer the same question so callers cannot forget part of the rule.

Here a user may rename a project only if the project is writable and the user is internal (`IsExternal` is `false`).

`Projects.CanRename` runs both checks. It guarantees `Writable` because `Projects.CanWrite` must succeed first:

<SyntaxTabs>
<Linq>

```csharp
public static partial class Projects
{
    [Step]
    public sealed partial record CanRename(
        [Ensures<Writable>] Project Project, bool IsExternal)
    {
        private IStep<Unit> Execute()
            => from _ in Projects.CanWrite(Project)
               select IsExternal ? Error(new AccessDenied(Project.Id)) : Ok();
    }
}
```

</Linq>
<Fluent>

```csharp
public static partial class Projects
{
    [Step]
    public sealed partial record CanRename(
        [Ensures<Writable>] Project Project, bool IsExternal)
    {
        private IStep<Unit> Execute()
            => Projects.CanWrite(Project)
                .Then(_ => IsExternal ? Error(new AccessDenied(Project.Id)) : Ok());
    }
}
```

</Fluent>
</SyntaxTabs>

<DoDont>
<Dont title="Makes each caller remember both checks">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.CanWrite(project)
where IsExternal ? Error(new AccessDenied(project.Id)) : Ok()
select Projects.Write.Rename(project, Name)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanWrite(project))
    .Do(project => IsExternal ? Error(new AccessDenied(project.Id)) : Ok())
    .Then(project => Projects.Write.Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

</Dont>
<Do title="Asks once whether the user may rename the project">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.CanRename(project, IsExternal)
select Projects.Write.Rename(project, Name)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanRename(project, IsExternal))
    .Then(project => Projects.Write.Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

</Do>
</DoDont>

## Move values to the step that needs them

If only one later line uses a value, load it in the step on that line. The caller then needs to know what the step returns, not which data it loads.

Here only the project summary needs the member count. The operation adds the project URL after the summary.

`Projects.GetSummary` loads the count and formats it with the project name:

<SyntaxTabs>
<Linq>

```csharp
public static partial class Projects
{
    [Step]
    public sealed partial record GetSummary(Project Project)
    {
        private IStep<string> Execute()
            => from count in Projects.CountMembers(Project.Id)
               select $"{Project.Name}: {count}";
    }
}
```

</Linq>
<Fluent>

```csharp
public static partial class Projects
{
    [Step]
    public sealed partial record GetSummary(Project Project)
    {
        private IStep<string> Execute()
            => Projects.CountMembers(Project.Id)
                .Map(count => $"{Project.Name}: {count}");
    }
}
```

</Fluent>
</SyntaxTabs>

<DoDont>
<Dont title="Loads the count in the caller">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
from count in Projects.CountMembers(project.Id)
let summary = $"{project.Name}: {count}"
select $"{summary} (/projects/{project.Id})"
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => Projects.CountMembers(project.Id)
        .Map(count => $"{project.Name}: {count}")
        .Map(summary => $"{summary} (/projects/{project.Id})"))
```

</Fluent>
</SyntaxTabs>

</Dont>
<Do title="Lets the summary load the count">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
from summary in Projects.GetSummary(project)
select $"{summary} (/projects/{project.Id})"
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => Projects.GetSummary(project)
        .Map(summary => $"{summary} (/projects/{project.Id})"))
```

</Fluent>
</SyntaxTabs>

</Do>
</DoDont>

## Give a long branch a name

If one arm of a branch takes several steps, put them in a private `IStep<T>` method. If other operations use the same branch, give it a step in the group, like `Projects.GetSummary` below. With one call per arm, you can read the alternatives side by side. If a branch needs a cast to `IStep<T>`, it is usually too big. Split it before adding the cast.

Here external users see only the name. Internal users see the full summary.

<DoDont>
<Dont title="Builds the summary inside the branch">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
select IsExternal
    ? Ok(project.Name)
    : (from count in Projects.CountMembers(project.Id)
       select $"{project.Name}: {count}")
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => IsExternal
        ? Ok(project.Name)
        : Projects.CountMembers(project.Id)
            .Map(count => $"{project.Name}: {count}"))
```

</Fluent>
</SyntaxTabs>

</Dont>
<Do title="Keeps one step in each arm">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
select IsExternal ? Ok(project.Name) : Projects.GetSummary(project)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => IsExternal ? Ok(project.Name) : Projects.GetSummary(project))
```

</Fluent>
</SyntaxTabs>

</Do>
</DoDont>

## End with the step

Return the last step directly. Name its value only if another line reads it. Here `select` runs the rename and returns the renamed project, just as `Then` does in the fluent version.

<DoDont>
<Dont title="Names a value just to return it">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.CanWrite(project)
from renamed in Projects.Write.Rename(project, Name)
select renamed
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanWrite(project))
    .Then(project => Projects.Write.Rename(project, Name))
    .Map(renamed => renamed)
```

</Fluent>
</SyntaxTabs>

</Dont>
<Do title="Returns the result of the rename">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.CanWrite(project)
select Projects.Write.Rename(project, Name)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanWrite(project))
    .Then(project => Projects.Write.Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

</Do>
</DoDont>

## Write separate operations instead of a flag

Write separate operations when a flag changes what an operation is allowed to do.

Renaming a missing project should fail with `ProjectNotFound`, while importing should create the missing project first. In this example, the third parameter of `Projects.Write.Update` is `bool CreateIfMissing`, but at the call site you only see `true` or `false`.

<DoDont>
<Dont title="Hides the difference in a flag">

```csharp
// Rename a project that exists
Projects.Write.Update(Id, Name, false)

// Create the project first if it is missing
Projects.Write.Update(Id, Name, true)
```

</Dont>
<Do title="Shows the difference in the name">

```csharp
// Rename a project that exists
new RenameProject(Id, Name)

// Create the project first if it is missing
Projects.Write.ImportName(Id, Name)
```

</Do>
</DoDont>

The wrong argument still compiles, so a rename could bring back a deleted project. A flag is fine for an option that does not change the main result, such as whether to send a notification.

## Use LINQ when you need earlier values

LINQ is clearer when a later line needs more than one [earlier value](./composition/then-do-map.md#use-an-earlier-value). Both versions combine the project's name with its member count:

<DoDont>
<Dont title="Nests calls to keep the project available">

```csharp
Projects.GetById(Id)
    .Then(project => Projects.CountMembers(project.Id)
        .Map(count => $"{project.Name}: {count}"))
```

</Dont>
<Do title="Uses both values on the last line">

```csharp
from project in Projects.GetById(Id)
from count in Projects.CountMembers(project.Id)
select $"{project.Name}: {count}"
```

</Do>
</DoDont>

In the fluent expression, `project` is only in scope inside the `Then` lambda, so `Map` must go inside it.

# Handle errors

An [expected error](./errors/index.md#expected-errors-and-exceptions) is an outcome that the caller knows how to handle, such as a missing project. A step returns it with `Error(...)`, and the caller handles it in a [`switch` on the result](./running-steps.md#run-a-step). An exception is different. It goes to the code that called the executor, and Foam does not include it in the result.

Throw in a leaf, not in an operation: a `throw` in a branch of an operation causes [FOAM201](./diagnostics/foam201.md).

## Do not call the executor inside a step

Combine steps in an operation and keep the executor in application code, such as an endpoint. When a leaf runs another step through `IStepExecutor`, Foam cannot see that step and therefore cannot list its expected errors for the caller.

Both examples look up a project by its ID and return its name. `ExecuteAsync` returns a result whose `Value` property provides the value of a successful step. Reading `Value` throws an exception if the step failed.

<Dont title="Turns a missing project into an exception">

```csharp
public static partial class Projects
{
    [Step]
    public readonly partial record struct GetNameById(int Id)
    {
        private async Task<string> Execute(
            IStepExecutor executor, CancellationToken ct)
        {
            var result = await executor.ExecuteAsync(Projects.GetById(Id), ct);
            return result.Value.Name;
        }
    }
}
```

</Dont>
<Do title="Keeps the lookup and its errors visible">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
select project.Name
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Map(project => project.Name)
```

</Fluent>
</SyntaxTabs>

</Do>

The red version compiles, but a missing project becomes an exception. In the green version, the caller receives `ProjectNotFound` and can handle it.

## Do not report a failed lookup as a missing project

Return `ProjectNotFound` only when the store has confirmed that the project does not exist. If the connection to the store is lost, you do not know whether the project exists. An import that receives `ProjectNotFound` could then try to create a project that is already there.

The second version below lets the exception reach your application's exception handler instead of catching it in the step. `ConnectionLostException` represents the exception your own store throws.

<Dont title="Reports a lost connection as a missing project">

```csharp
public static partial class Projects
{
    [Step]
    public readonly partial record struct GetById(int Id)
    {
        private Result<Project> Execute(ProjectStore store)
        {
            try
            {
                return store.Find(Id) is { } project
                    ? Ok(project)
                    : Error(new ProjectNotFound(Id));
            }
            catch (ConnectionLostException)
            {
                return Error(new ProjectNotFound(Id));
            }
        }
    }
}
```

</Dont>
<Do title="Reports a missing project only after a successful lookup">

```csharp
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

</Do>

## Recover only from the error you mean

[`OrElse`](./errors/handling-errors.md#orelse) lets you run another step after an expected error. Name the error you want to recover from. `OrElse` never reacts to exceptions.

Create a project only when the lookup returns `ProjectNotFound`. Passing the step directly to `OrElse` runs it after every expected error. If you later add a `ProjectDeleted` error to the lookup, projects that were deleted on purpose would be created again.

<DoDont>
<Dont title="Creates a project after every expected error (FOAM304)">

```csharp
Projects.GetById(Id)
    .OrElse(Projects.Write.Create(Id))
```

</Dont>
<Do title="Passes other errors to the caller">

```csharp
Projects.GetById(Id)
    .OrElse(error => error switch
    {
        ProjectNotFound missing
            => Projects.Write.Create(missing.Id),
        _ => error
    })
```

</Do>
</DoDont>

The lambda can return either a step or an error. The `_ => error` arm passes every other expected error to the caller unchanged. Foam reports the build warning [FOAM304](./diagnostics/foam304.md) for the short form, even when the lookup has only one expected error today.

## Put the fallback before the steps that need it

To keep the later steps running after recovery, attach `OrElse` directly to the step that fails.

This example renames a project and creates it if it does not exist yet. `Projects.Write.Create` only creates a default project called `"Untitled"`. For both new and existing projects, `Projects.Write.Rename` sets the requested name after the permission check.

<DoDont>
<Dont title="Creates the project but skips the rename">

<SyntaxTabs>
<Linq>

```csharp
(from project in Projects.GetById(Id)
 where Projects.CanWrite(project)
 select Projects.Write.Rename(project, Name))
    .OrElse(error => error switch
    {
        ProjectNotFound missing
            => Projects.Write.Create(missing.Id),
        _ => error
    })
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanWrite(project))
    .Then(project => Projects.Write.Rename(project, Name))
    .OrElse(error => error switch
    {
        ProjectNotFound missing
            => Projects.Write.Create(missing.Id),
        _ => error
    })
```

</Fluent>
</SyntaxTabs>

</Dont>
<Do title="Checks and renames the new project too">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
    .OrElse(error => error switch
    {
        ProjectNotFound missing
            => Projects.Write.Create(missing.Id),
        _ => error
    })
where Projects.CanWrite(project)
select Projects.Write.Rename(project, Name)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .OrElse(error => error switch
    {
        ProjectNotFound missing
            => Projects.Write.Create(missing.Id),
        _ => error
    })
    .Do(project => Projects.CanWrite(project))
    .Then(project => Projects.Write.Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

</Do>
</DoDont>

In the first version, `OrElse` covers the whole operation. A missing project skips the check and rename, and the operation succeeds with a project still called `"Untitled"`. In the second version, `OrElse` covers only the lookup, so the new project goes through the check and gets the requested name if the check passes.

Put `OrElse` at the end when the fallback should replace the result of the whole operation.

# Add behavior around operations

A [wrapper](./wrapping-steps.md) is a step that runs another step, and you use it when work must run inside something like a transaction. A listener observes steps so you can log or measure them without changing your operations.

## Put the transaction in a wrapper

When several writes need a transaction, put the transaction handling into one wrapper. Otherwise, each operation has to repeat the same calls, and one that forgets to commit saves nothing.

In this example, `StageRename` is an operation that loads the project, checks it and adds the rename to the open transaction without saving it. Four calls surround it:

- `Transactions.Begin` opens the transaction and returns its handle, called `lease` here.
- `Provide` makes the handle available to the [steps inside](./resources/transactions.md#provide) `StageRename`.
- `Transactions.Commit` saves the changes. It runs only when the work succeeds.
- `Using` closes the transaction, even when something fails.

`Using` and `Provide` come from `Foam.Flow`. Put shared wrappers in `Operators`. Add `global using static ProjectTracker.OperatorsExtensions;` to call `Transaction(work)` without qualifying it. Keep entity calls such as `Transactions.Begin()` qualified.

<DoDont>
<Dont title="Repeats the transaction for each write">

<SyntaxTabs>
<Linq>

```csharp
Using(Transactions.Begin(), lease =>
    from project in Provide(
        new StageRename(Id, Name), lease)
    from _ in Transactions.Commit(lease)
    select project)
```

</Linq>
<Fluent>

```csharp
Using(Transactions.Begin(), lease =>
    Provide(new StageRename(Id, Name), lease)
        .Do(_ => Transactions.Commit(lease)))
```

</Fluent>
</SyntaxTabs>

</Dont>
<Do title="Uses one wrapper for every write">

```csharp
Transaction(new StageRename(Id, Name))
```

</Do>
</DoDont>

In the wrapper below, `Next` is the work you pass to `Transaction`, and `T` is the type of its result.

<SyntaxTabs>
<Linq>

```csharp
public static partial class Operators
{
    [Step]
    public sealed partial record Transaction<T>(IStep<T> Next)
    {
        private IStep<T> Execute()
            => Using(
                Transactions.Begin(),
                lease =>
                    from value in Provide(Next, lease)
                    from _ in Transactions.Commit(lease)
                    select value);
    }
}
```

</Linq>
<Fluent>

```csharp
public static partial class Operators
{
    [Step]
    public sealed partial record Transaction<T>(IStep<T> Next)
    {
        private IStep<T> Execute()
            => Using(
                Transactions.Begin(),
                lease => Provide(Next, lease)
                    .Do(_ => Transactions.Commit(lease)));
    }
}
```

</Fluent>
</SyntaxTabs>

See [Entity Framework Core](./resources/entity-framework-core.md) for an example of `Transactions.Begin` and `Transactions.Commit`.

## Log steps with a listener

A [listener](./observing-steps.md#write-a-listener) lets you log steps from one place. With a logging step, every caller has to remember to add it. A forgotten one leaves a gap in the log.

This listener logs the start of both `RenameProject` and `Projects.Write.ImportName`:

<Dont title="Needs a logging step at every call">

<SyntaxTabs>
<Linq>

```csharp
from _ in Calls.LogStart("RenameProject")
select new RenameProject(Id, Name)
```

</Linq>
<Fluent>

```csharp
Calls.LogStart("RenameProject")
    .Then(new RenameProject(Id, Name))
```

</Fluent>
</SyntaxTabs>

</Dont>
<Do title="Logs both operations from one place">

```csharp
public sealed class ProjectListener(ILogger<ProjectListener> log)
    : StepListener
{
    public override bool CanHandle(StepInfo step)
        => step.Type == typeof(RenameProject)
            || step.Type == typeof(Projects.Write.ImportName);

    public override IDisposable Execute(StepInfo step)
    {
        log.LogInformation("Starting {Step}", step.Name);
        return EmptyScope;
    }
}
```

</Do>

`CanHandle` selects the steps. The listener's `Execute` is a notification: Foam calls it before each selected step runs, but the listener does not run the step itself. Foam disposes the returned object when the step ends. Return `EmptyScope` when there is nothing to do then.

In an application, use `AddFoam` to register Foam's executor in your service container. The next call adds the listener to it:

```csharp
services.AddFoam().AddDiagnosticEventListener<ProjectListener>();
```

[Your First Step](./first-step.md#run-the-operation) uses `new StepExecutor(services)`, which creates an executor without listeners. Get `IStepExecutor` from the container instead.

A listener must not throw an exception, because Foam does not catch it and the operation ends.

# Run steps at the same time

`WhenAll` lets steps overlap to reduce waiting time. The steps must not depend on each other's results, and any services they share must support concurrent use.

In this example, `Projects.Fetch` and `Projects.CountMembers` call different services and need only the `Id`:

<DoDont>
<Dont title="Makes the second request wait">

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.Fetch(Id)
from count in Projects.CountMembers(Id)
select $"{project.Name}: {count}"
```

</Linq>
<Fluent>

```csharp
Projects.Fetch(Id)
    .Then(project => Projects.CountMembers(Id)
        .Map(count => $"{project.Name}: {count}"))
```

</Fluent>
</SyntaxTabs>

</Dont>
<Do title="Lets the two requests overlap">

<SyntaxTabs>
<Linq>

```csharp
from both in WhenAll(
    Projects.Fetch(Id), Projects.CountMembers(Id))
select $"{both.Item1.Name}: {both.Item2}"
```

</Linq>
<Fluent>

```csharp
WhenAll(Projects.Fetch(Id), Projects.CountMembers(Id))
    .Map((project, count) =>
        $"{project.Name}: {count}")
```

</Fluent>
</SyntaxTabs>

</Do>
</DoDont>

Only asynchronous work overlaps. Steps that never wait still run one after the other, so a calculation does not get faster.

`WhenAll` takes two to four steps, starts them in order and waits for every step it has started.

If either lookup in the example fails, Foam asks the other to cancel. Cancellation cannot undo a change that has already been saved, though. If a write must happen only when a lookup succeeds, run it after the lookup.

## Do not share a DbContext between overlapping steps

Do not overlap queries on an Entity Framework Core `DbContext`, because it cannot run two queries at once. All steps in a run get their [scoped services](./running-steps.md#services-and-scopes) from the same scope, so they normally share one `DbContext`. This also applies to `WhenAll`.

Use `ForEach` to run `Projects.GetStoredById` for one ID at a time. `ParallelForEach` can start the next item while earlier ones are still waiting, up to a limit:

<DoDont>
<Dont title="Can run two queries at once on one context">

```csharp
ParallelForEach(
    Ids, id => Projects.GetStoredById(id))
```

</Dont>
<Do title="Runs one query at a time">

```csharp
ForEach(
    Ids, id => Projects.GetStoredById(id))
```

</Do>
</DoDont>

`ForEach` finishes each item before starting the next, so queries never overlap. Use `ParallelForEach` for work that can safely overlap, such as making an HTTP request for each project.

# Quick reference

Where a row compares LINQ with fluent syntax, the LINQ form comes first.

| You want to                                         | Use                                                             |
| --------------------------------------------------- | --------------------------------------------------------------- |
| Name a calculation or part of a plan                | A private method returning `Result<T>` or `IStep<T>`            |
| Use a service for a lookup in just one operation    | A private `[Step]` inside the operation, created with `new`     |
| Call a shared step                                  | `Projects.GetById(id)`                                          |
| Run a command or query                              | `await executor.ExecuteAsync(new RenameProject(id, name))`      |
| Require a scope for every write                     | `[Requires<TransactionScope>]` on the `Write` group             |
| Import shared wrappers                              | `global using static ProjectTracker.OperatorsExtensions;`       |
| Run a step that needs an earlier value              | `from` or `Then`                                                |
| Run a check and keep the value                      | `where` or `Do`                                                 |
| Require a check on a lookup result                  | `[return: Requires<Authorized>]` on the lookup's `Execute`      |
| Run an action and keep the previous value           | `from _ in` followed by `select` of the previous value, or `Do` |
| Run an action only when needed                      | `When(condition, step)`                                         |
| Calculate a value for a later line                  | `let` or `Map`                                                  |
| Calculate the value to return                       | `select` or `Map`                                               |
| Run another step after an expected error            | [`OrElse`](./errors/handling-errors.md#orelse)                  |
| Run work inside something, such as a transaction    | A [wrapper](./wrapping-steps.md)                                |
| Log or measure steps                                | A [listener](./observing-steps.md#write-a-listener)             |
| Wait for two to four independent steps              | [`WhenAll`](./composition/when-all.md)                          |
| Run a step for every item, in order                 | [`ForEach`](./composition/for-each.md)                          |
| Wait for many independent items, such as HTTP calls | [`ParallelForEach`](./composition/when-all.md#parallelforeach)  |
