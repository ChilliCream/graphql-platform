---
title: "Conditions"
description: "Make a Foam step require a condition, such as a writable project, and let the build fail when an operation does not establish it."
---

A **condition** is something that must be true about a value. This page shows how to require a writable project before a write and a permission check after a lookup, so that an operation that forgets the check fails to build.

In [Your First Step](../first-step.md), `RenameProject` passes the project from `Projects.GetById` straight to `Projects.Write.Rename`. Here you'll put `Projects.CanWrite` between the lookup and the write. At run time, `Projects.CanWrite` stops the operation if the project is read-only. At build time, Foam checks that every path to `Projects.Write.Rename` establishes `Writable` for that same project.

# Requires, Ensures and Proves

`Projects.Write.Rename` is a **leaf**: it saves the project itself. `Projects.CanWrite` is an **operation**, also called a composition. It calls a `bool` method, `IsWritable`, and uses the answer to choose between success and an error.

| Attribute                        | Where it goes in this example                    | What it means                                                                   |
| -------------------------------- | ------------------------------------------------ | ------------------------------------------------------------------------------- |
| `[Requires<Writable>]`           | On the project passed to `Projects.Write.Rename` | The caller must establish `Writable` before the write.                          |
| `[return: Requires<Authorized>]` | On `Execute` of `ProjectTasks.GetById`           | The caller must establish `Authorized` on the task before it succeeds.          |
| `[Ensures<Writable>]`            | On the project passed to `Projects.CanWrite`     | If the operation succeeds, the project is writable. Foam checks this guarantee. |
| `[Proves<Writable>]`             | On the project passed to `IsWritable`            | A `true` answer proves `Writable`. Foam trusts the method.                      |

An operation can also [combine several checks](#guarantee-a-condition-from-an-operation). If you put `Ensures` on a leaf or `Proves` on an operation, [FOAM405](../diagnostics/foam405.md) tells you which attribute belongs there.

# Write the check

The empty class `Writable` names the condition. Keep it private to `Projects` so other projects can call `Projects.CanWrite` but cannot write their own check that proves `Writable`. The method `IsWritable` checks it by reading the `Project.Writable` property:

```csharp
public sealed record AccessDenied(int Id);

public static partial class Projects
{
    private sealed class Writable;

    [Step]
    public sealed partial record CanWrite([Ensures<Writable>] Project Project)
    {
        private static bool IsWritable([Proves<Writable>] Project project) => project.Writable;

        private IStep<Unit> Execute()
            => IsWritable(Project)
                ? Ok()
                : Error(new AccessDenied(Project.Id));
    }
}
```

`Projects.CanWrite` returns `AccessDenied` when `IsWritable` answers `false`. On success, the caller needs no value back. That's what `Unit` means in `IStep<Unit>` and why `Ok()` takes no argument.

Foam verifies `[Ensures<Writable>]` by checking that `Projects.CanWrite` can succeed only when `IsWritable(Project)` answers `true`. If you return `Ok()` for both answers, the build fails with [FOAM402](../diagnostics/foam402.md).

# Ask for the check

Put the requirement on the step that needs it. Add `[Requires<Writable>]` to the `Project` input of `Projects.Write.Rename` and leave the code that saves the project unchanged:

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

Now look at the original operation. It passes `project` straight from the lookup to `Projects.Write.Rename`. No step establishes `Writable` for that project:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
select Projects.Write.Rename(project, Name) // FOAM401
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => Projects.Write.Rename(project, Name)) // FOAM401
```

</Fluent>
</SyntaxTabs>

Foam reports a build error:

```text wrap
error FOAM401: 'Projects.Write.Rename(project, Name)' requires 'Writable' on input 'Project' with value 'project'.
```

In the [FOAM401](../diagnostics/foam401.md) error message, `Project` is the name of the input of `Projects.Write.Rename`, while `project` is the variable passed to it in the operation.

Foam verifies the requirements of `Projects.Write.Rename` in a composition, where it can see which steps run before it. Passing `Projects.Write.Rename(project, name)` straight to `ExecuteAsync` is a build error, [FOAM410](../diagnostics/foam410.md). Run the whole operation with `executor.ExecuteAsync(new RenameProject(id, name))` instead.

# Run the check before the write

Run `Projects.CanWrite` between the lookup and the write, on the same project that you pass to `Projects.Write.Rename`. With the check in place, the operation builds again:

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

In a normal LINQ query, `where` filters items out. In Foam, `where` runs a step that can fail, as does `Do` in method syntax. If `Projects.CanWrite` returns `AccessDenied`, the operation stops without running `Projects.Write.Rename`, and the caller receives `AccessDenied`. If the check succeeds, the same project continues to `Projects.Write.Rename`.

<FoamVisual name="then" caption="Pick an outcome and press Next to see which steps run and what the caller gets." />

In the code from [Your First Step](../first-step.md), the switch over the result in `Program.cs` now needs an arm such as `AccessDenied => "Read-only project"`.

# What the build cannot tell you

Foam checks how `Projects.CanWrite` uses the answer, not how `IsWritable` computes it. If `IsWritable` returns `true` for a read-only project by mistake, the operation still builds. [Test the check](../testing.md#test-a-check) with both kinds of project.

Foam also cannot tell whether another request changes the stored project between the check and the write. The code that saves the project must handle such changes. One way to do this is to save only if the stored version still matches the version that was loaded. If the versions differ, return an expected error.

# Require several conditions

An input can require several conditions, listed in one pair of square brackets. Keeping conditions separate lets another step require only the one it needs.

In this example, `Projects.Write.Publish` requires a project to be writable and have a name. `Projects.CanWrite` establishes `Writable`, while `Projects.CanPublish` establishes `Complete` by checking only the project's name. To keep the example short, `Projects.Write.Publish` only saves the project.

```csharp
public sealed class Complete;

public sealed record NameMissing(int Id);

public static partial class Projects
{
    [Step]
    public sealed partial record CanPublish(
        [Ensures<Complete>] Project Project)
    {
        private static bool IsComplete([Proves<Complete>] Project project) => project.Name.Length > 0;

        private IStep<Unit> Execute()
            => IsComplete(Project)
                ? Ok()
                : Error(new NameMissing(Project.Id));
    }
}

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Publish(
            [Requires<Writable>, Requires<Complete>] Project Project)
        {
            private Project Execute(ProjectStore store)
            {
                store.Save(Project);
                return Project;
            }
        }
    }
}
```

The operation runs both checks on the same project:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.CanWrite(project)
where Projects.CanPublish(project)
select Projects.Write.Publish(project)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanWrite(project))
    .Do(project => Projects.CanPublish(project))
    .Then(project => Projects.Write.Publish(project))
```

</Fluent>
</SyntaxTabs>

If either condition is missing, the build fails. At run time, the first check that fails stops the operation before `Projects.Write.Publish` can run.

## Report every failed check

`Validate` runs several checks in order and collects their expected errors, so the caller learns about all of them at once.

In this example, the checks are grouped so that the caller can find out both that the project is not writable and that it has no name.

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
from _ in Validate(Projects.CanWrite(project), Projects.CanPublish(project))
select Projects.Write.Publish(project)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => Validate(Projects.CanWrite(project), Projects.CanPublish(project))
        .Then((_, _) => Projects.Write.Publish(project)))
```

</Fluent>
</SyntaxTabs>

If any of the checks return expected errors, the caller receives them together in a single `ValidationFailed`, and `Projects.Write.Publish` does not run. But if a check throws an exception, the operation stops immediately and the caller receives the exception instead.

`Validate` returns one empty value for each check, which `_` and `(_, _)` ignore.

After `Validate`, `Projects.Write.Publish` can rely on both `Writable` and `Complete` because it runs only if both checks have succeeded. A step inside `Validate` cannot rely on a condition from an earlier check in the same group, because that check may have failed.

# Guarantee a condition from an operation

If several operations run `Projects.CanWrite` and `Projects.CanPublish` together, you can give that pair a name. `Projects.CanWriteAndPublish` guarantees that its input is both `Writable` and `Complete` when it succeeds.

Declare both conditions with `Ensures`. Foam verifies them by following the calls to `Projects.CanWrite` and `Projects.CanPublish`:

```csharp
public static partial class Projects
{
    [Step]
    public sealed partial record CanWriteAndPublish(
        [Ensures<Writable>, Ensures<Complete>] Project Project)
    {
        private IStep<Unit> Execute()
            => Projects.CanWrite(Project).Then(Projects.CanPublish(Project));
    }
}
```

The caller now runs one step before `Projects.Write.Publish`. If that step succeeds, both conditions hold for `project`:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.CanWriteAndPublish(project)
select Projects.Write.Publish(project)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanWriteAndPublish(project))
    .Then(project => Projects.Write.Publish(project))
```

</Fluent>
</SyntaxTabs>

`Ensures` is optional, except in an operation that [calls itself](../composition/for-each.md#recursion). Otherwise, Foam can work out which conditions hold from the steps alone. The difference is where you find out about a missing check.

Leave out `Projects.CanPublish` and the operation can succeed without establishing `Complete`. With `[Ensures<Complete>]`, Foam reports [FOAM402](../diagnostics/foam402.md) here, on `Projects.CanWriteAndPublish`. Without it, you'd only see [FOAM401](../diagnostics/foam401.md) at each call to `Projects.Write.Publish` that relied on this check. Restore `Projects.CanPublish` so every successful path establishes both conditions.

```csharp
public static partial class Projects
{
    [Step]
    public sealed partial record CanWriteAndPublish( // FOAM402
        [Ensures<Writable>, Ensures<Complete>] Project Project)
    {
        private IStep<Unit> Execute() => Projects.CanWrite(Project);
    }
}
```

# Prove a condition on a return value

`Projects.Write.CreateDraft` sets the writable flag itself when it creates a project. There's no need to read that flag back in a separate check. A leaf can prove a condition about the value it returns by putting `[return: Proves<Writable>]` on `Execute`:

```csharp
public static partial class Projects
{
    public static partial class Write
    {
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
    }
}
```

An operation can now pass the draft directly to `Projects.Write.Rename` without calling `Projects.CanWrite`:

<SyntaxTabs>
<Linq>

```csharp
from draft in Projects.Write.CreateDraft(Id)
select Projects.Write.Rename(draft, Name)
```

</Linq>
<Fluent>

```csharp
Projects.Write.CreateDraft(Id)
    .Then(draft => Projects.Write.Rename(draft, Name))
```

</Fluent>
</SyntaxTabs>

`Projects.Write.CreateDraft` proves only `Writable`. If you want to publish the draft, you still need to establish `Complete`. And because Foam trusts `Proves`, test that `Projects.Write.CreateDraft` really does return a writable project.

For an operation, `[return: Ensures<...>]` is optional, [as it is for an input](#guarantee-a-condition-from-an-operation). If an operation loads a project, checks that it's writable and returns it, Foam can follow that project back to the caller. The caller can pass it to `Projects.Write.Rename` without checking it again.

# Ask for a check on a result

`[return: Requires<Authorized>]` on a lookup makes a missing permission check a build error, even in a query that never writes anything. Use it when most callers check permission on the record they load. If they check the project instead of its tasks, [pass the checked project to the lookup](../best-practices.md#make-a-lookup-ask-for-its-check) instead.

`Requires` on an input asks for the check before the call. `Requires` on the result asks for it after the call, before the operation succeeds.

Here `ProjectTasks.GetById` loads a task from a dictionary. It asks for `Authorized` but doesn't run a check:

```csharp
public sealed record ProjectTask(int Id, string Title, int NextId);
public sealed record TaskNotFound(int Id);
public sealed class Authorized;

public static partial class ProjectTasks
{
    [Step]
    public readonly partial record struct GetById(int Id)
    {
        [return: Requires<Authorized>]
        private Result<ProjectTask> Execute(IReadOnlyDictionary<int, ProjectTask> tasks)
            => tasks.TryGetValue(Id, out var task)
                ? Ok(task)
                : Error(new TaskNotFound(Id));
    }
}
```

The lookup doesn't know whether the caller will read, change or delete the task. That's why `Authorized` is general. It's a class in your application, not part of Foam. Each permission check proves it alongside its own condition. Here `ITaskAccess` tells the check whether the signed-in user can read the task:

```csharp
public interface ITaskAccess
{
    bool CanRead(ProjectTask task);
}

public sealed class TaskReadable;

public static partial class ProjectTasks
{
    [Step]
    public readonly partial record struct CanRead(
        [Proves<TaskReadable>, Proves<Authorized>] ProjectTask Task)
    {
        private Result<Unit> Execute(ITaskAccess access)
            => access.CanRead(Task) ? Ok() : Error(new AccessDenied(Task.Id));
    }
}
```

The query checks the task before returning its title:

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record GetTaskTitle(int Id)
{
    private IStep<string> Execute()
        => from task in ProjectTasks.GetById(Id)
           where ProjectTasks.CanRead(task)
           select task.Title;
}
```

</Linq>
<Fluent>

```csharp
[Step]
public sealed partial record GetTaskTitle(int Id)
{
    private IStep<string> Execute()
        => ProjectTasks.GetById(Id)
            .Do(task => ProjectTasks.CanRead(task))
            .Map(task => task.Title);
}
```

</Fluent>
</SyntaxTabs>

Leave out `CanRead` and you get [FOAM411](../diagnostics/foam411.md). Returning just the title doesn't change which value needs the check:

<SyntaxTabs>
<Linq>

```csharp
from task in ProjectTasks.GetById(Id) // FOAM411
select task.Title
```

</Linq>
<Fluent>

```csharp
ProjectTasks.GetById(Id) // FOAM411
    .Map(task => task.Title)
```

</Fluent>
</SyntaxTabs>

Foam checks every path on which the operation succeeds. It can't tell that you checked the wrong permission if both checks prove `Authorized`. And it can't report a missing result check on a lookup without the attribute.

## Leave the check to the caller

An operation with `[return: Requires<Authorized>]` leaves the check to its caller, but only for the value that it returns. Every other loaded value must be checked in the operation.

`GetNextTask` loads one task to find the ID of the next. The caller can check the second task, but it never sees the first. That's why `GetNextTask` checks `first` itself:

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record GetNextTask(int FirstId)
{
    [return: Requires<Authorized>]
    private IStep<ProjectTask> Execute()
        => from first in ProjectTasks.GetById(FirstId)
           where ProjectTasks.CanRead(first)
           select ProjectTasks.GetById(first.NextId);
}
```

</Linq>
<Fluent>

```csharp
[Step]
public sealed partial record GetNextTask(int FirstId)
{
    [return: Requires<Authorized>]
    private IStep<ProjectTask> Execute()
        => ProjectTasks.GetById(FirstId)
            .Do(first => ProjectTasks.CanRead(first))
            .Then(first => ProjectTasks.GetById(first.NextId));
}
```

</Fluent>
</SyntaxTabs>

For a plain list, a check of each item in a `ForEach` over the returned list counts. This works for arrays and .NET collection types. Check a type with members of its own, such as a page with a total count, as a whole. A check of the items says nothing about the count.

# Let the caller decide with When

`Projects.CanWrite` always returns `AccessDenied` for a read-only project. If one caller needs to report a different error, you can [leave the choice to the caller](../best-practices.md#return-an-error-from-the-check-or-a-bool-with-when) by returning a `bool` instead.

A step that answers `false` has succeeded too. That's why `Projects.HasWriteAccess` adds `When = true` to `Proves`: only the answer `true` proves `Writable`.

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

Test the answer before calling `Projects.Write.Rename`. Here the operation returns `ProjectNotFound` when `allowed` is `false`. That way, someone who can't write to a project can't tell from the error whether it exists.

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
from allowed in Projects.HasWriteAccess(project)
where allowed ? Ok() : Error(new ProjectNotFound(project.Id))
select Projects.Write.Rename(project, Name)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.HasWriteAccess(project)
        .Then(allowed => allowed
            ? Ok()
            : Error(new ProjectNotFound(project.Id))))
    .Then(project => Projects.Write.Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

Test the answer in a [conditional](./branches-and-loops.md#branch-on-the-answer-of-a-check) with `allowed` or `!allowed`. You can also [combine it with another test](./branches-and-loops.md#combine-the-answer-with-another-test): `allowed && other` works, because both have to be `true`. `allowed || other` does not, because `other` alone can be enough. Foam also can't follow the answer through an operation that returns the `bool`. If you [ignore or change the answer](./losing-a-condition.md#answers-that-do-not-count), `Projects.Write.Rename` is missing its check and you get [FOAM401](../diagnostics/foam401.md#the-answer-of-the-check-is-not-tested).

If you omit `When = true` here, `Proves` counts both answers as proof. [FOAM409](../diagnostics/foam409.md) warns you to specify which answer counts. Use `When = false` if it's the negative answer that proves your condition. The leaf must return `bool` or `Result<bool>`, also in a `Task` or a `ValueTask`, to use this option ([FOAM408](../diagnostics/foam408.md)).

## Test both answers

Foam doesn't check the code in `Projects.HasWriteAccess`. A bug that makes it return `true` for every project would still let the operation build. [Test both answers](../testing.md#test-each-answer-of-a-check-with-when): expect `true` for a writable project and `false` for a read-only one. Compare `result.Value`, since `result.IsOk` is `true` in both cases.

```csharp
public class HasWriteAccessTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HasWriteAccess_Should_ReturnTheFlag_When_CheckingAProject(bool writable)
    {
        // arrange
        var executor = new StepExecutor();
        var project = new Project(1, "Draft", writable);

        // act
        var result = await executor.ExecuteAsync(
            Projects.HasWriteAccess(project), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(writable, result.Value);
    }
}
```

# Check with a method

A `bool` method with `Proves` counts as a check only if the caller can name the condition type. With the private `Writable` above, operations outside the group must call `Projects.CanWrite(project)`.

To let those operations call `project.IsWritable()` directly, make `Writable` public instead. Any project can then write its own check for that condition.

```csharp
public static partial class Projects
{
    public sealed class Writable;

    public static bool IsWritable([Proves<Writable>] this Project project)
        => project.Writable;
}
```

Only the answer `true` proves `Writable`, so there is no `When` to write. Test the call in a conditional, as you would test the answer of `Projects.HasWriteAccess`:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where project.IsWritable()
    ? Ok()
    : Error(new AccessDenied(project.Id))
select Projects.Write.Rename(project, Name)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => project.IsWritable()
        ? Ok()
        : Error(new AccessDenied(project.Id)))
    .Then(project => Projects.Write.Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

You can also name the answer first, as in `let allowed = project.IsWritable()`. Foam trusts the method as it trusts a leaf, so test it with a writable and a read-only project.

The method must return exactly `bool`. A method that returns `Task<bool>` or `bool?`, an indexer, a delegate, a lambda and a local function prove nothing, and `Proves` on one of their inputs is the error [FOAM408](../diagnostics/foam408.md). If the check has to wait for something, write a leaf. The attribute also has to be on the method that C# calls: when you call it through an interface, that is the method of the interface.

# Use one check for many conditions

Reading a project and exporting it may require different permissions, even if you ask the same service about both. You can keep the two conditions distinct without writing the check twice.

Give each condition type a `Permission` property with the text the service expects. You define `IPermissionProof` in your application. Foam doesn't know this interface or interpret the permission strings. It tracks the condition types, `Readable` and `Exportable`.

```csharp
public interface IPermissionProof
{
    static abstract string Permission { get; }
}

public sealed class Readable : IPermissionProof
{
    public static string Permission => "project:read";
}

public sealed class Exportable : IPermissionProof
{
    public static string Permission => "project:export";
}
```

Now write one generic leaf, `RequirePermission<TProof>`. The `static abstract` property lets it read `TProof.Permission` and ask `ICurrentUser`, your application's service for the current user's permissions. If the user lacks the permission, `PermissionDenied` tells the caller which one is missing.

C# doesn't allow a type parameter in `[Proves<TProof>]`. Write `[Proves(nameof(TProof))]` instead. That tells Foam to use the type the caller supplies for `TProof`. When this leaf succeeds, the condition holds for the project you passed in.

```csharp
public interface ICurrentUser
{
    bool Has(string permission, Project project);
}

public sealed record PermissionDenied(string Permission);

public static partial class Projects
{
    [Step]
    public readonly partial record struct RequirePermission<TProof>(
        [Proves(nameof(TProof))] Project Project)
        where TProof : IPermissionProof
    {
        private Result<Unit> Execute(ICurrentUser user)
            => user.Has(TProof.Permission, Project)
                ? Ok()
                : Error(new PermissionDenied(TProof.Permission));
    }
}
```

A generic leaf can return a `Result` as long as neither the value type nor the error types use its type parameter ([FOAM505](../diagnostics/foam505.md)). Here those types are `Unit` and `PermissionDenied`.

The step that needs the permission still uses `Requires`. `Projects.Export` needs `Exportable` before it turns the project into a line of text:

```csharp
public static partial class Projects
{
    [Step]
    public readonly partial record struct Export(
        [Requires<Exportable>] Project Project)
    {
        private string Execute() => $"{Project.Id};{Project.Name}";
    }
}
```

Call `Projects.RequirePermission<Exportable>(project)` to check `project:export` and prove `Exportable`. Write the type argument explicitly. C# can't infer which permission you want from `project` alone ([FOAM407](../diagnostics/foam407.md)).

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.RequirePermission<Exportable>(project)
select Projects.Export(project)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.RequirePermission<Exportable>(project))
    .Then(project => Projects.Export(project))
```

</Fluent>
</SyntaxTabs>

Change the type argument to `Readable` and the operation no longer builds. The check takes the right project, but it proves the wrong condition. [FOAM401](../diagnostics/foam401.md) at `Projects.Export` tells you that `Exportable` is missing:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.RequirePermission<Readable>(project)
select Projects.Export(project) // FOAM401
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.RequirePermission<Readable>(project))
    .Then(project => Projects.Export(project)) // FOAM401
```

</Fluent>
</SyntaxTabs>

To use one check for several types of values, including structs, see [The check receives a boxed struct](../diagnostics/foam401.md#the-check-receives-a-boxed-struct).

# Compare two values

To require `Amount > 30`, give the rule a name like `LargeOrder`. Put the comparison in the `bool` method that proves `LargeOrder`, not in the empty class that names the condition.

To add a member to a project, compare the current member count with the project's limit. Both numbers come from your application at run time. Put them in one record so the condition applies to a single value. `Projects.CanAddMember` tests `IsBelowLimit` and returns `MemberLimitReached` if the project is full:

```csharp
public sealed record MemberCount(int Current, int Limit);

public sealed class BelowLimit;

public sealed record MemberLimitReached(int Limit);

public static partial class Projects
{
    [Step]
    public sealed partial record CanAddMember(
        [Ensures<BelowLimit>] MemberCount Count)
    {
        private static bool IsBelowLimit([Proves<BelowLimit>] MemberCount count)
            => count.Current < count.Limit;

        private IStep<Unit> Execute()
            => IsBelowLimit(Count)
                ? Ok()
                : Error(new MemberLimitReached(Count.Limit));
    }
}
```

`Projects.Write.AddMember` requires `BelowLimit` on its `MemberCount` input. To keep the example short, `Projects.GetMemberLimit` returns `10` in place of a lookup, and `Projects.Write.AddMember` returns an updated count without saving it:

```csharp
public static partial class Projects
{
    [Step]
    public readonly partial record struct GetMemberLimit(int Id)
    {
        private int Execute() => 10;
    }
}

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct AddMember(
            int Id, [Requires<BelowLimit>] MemberCount Count)
        {
            private MemberCount Execute()
                => Count with { Current = Count.Current + 1 };
        }
    }
}
```

The operation gets the current count from `Projects.CountMembers`, another step of your application. Use both numbers to create one record and pass the same `count` to `Projects.CanAddMember` and `Projects.Write.AddMember`:

<SyntaxTabs>
<Linq>

```csharp
from current in Projects.CountMembers(Id)
from limit in Projects.GetMemberLimit(Id)
let count = new MemberCount(current, limit)
where Projects.CanAddMember(count)
select Projects.Write.AddMember(Id, count)
```

</Linq>
<Fluent>

```csharp
Projects.CountMembers(Id)
    .Then(current => Projects.GetMemberLimit(Id)
        .Map(limit => new MemberCount(current, limit)))
    .Do(count => Projects.CanAddMember(count))
    .Then(count => Projects.Write.AddMember(Id, count))
```

</Fluent>
</SyntaxTabs>

Below the limit, you get a record with one more member. At or above the limit, you get `MemberLimitReached`. If you also save the change, account for another request adding a member after the check.

The name `count` matters here. If you construct the record inside `Projects.CanAddMember(...)`, Foam has no named value to attach `BelowLimit` to ([FOAM404](../diagnostics/foam404.md)). Creating a second record for `Projects.Write.AddMember` gives you [FOAM401](../diagnostics/foam401.md), even if both numbers are identical. Only the first record passed the check.

# Keep a check with the value it protects

A value can also be a group. Give it a private constructor when only its own steps should create it. Here `ProjectName.Check(text)` returns a `ProjectName` only if the text contains a name:

```csharp
public sealed record EmptyName;

public sealed partial class ProjectName
{
    private ProjectName(string text) => Text = text;

    public string Text { get; }

    [Step]
    public readonly partial record struct Check(string Text)
    {
        private Result<ProjectName> Execute()
            => string.IsNullOrWhiteSpace(Text)
                ? Error(new EmptyName())
                : Ok(new ProjectName(Text.Trim()));
    }
}
```

A step that takes a `ProjectName` can use its `Text` without checking it again.

# Special cases

- [Losing a Condition](./losing-a-condition.md) explains why a second lookup needs a fresh check and which changes to a `bool` answer make it stop counting.
- [Branches and Loops](./branches-and-loops.md) shows how to branch on a `bool` answer and where to put checks in `?:`, `ForEach` and `WhenAll`.
