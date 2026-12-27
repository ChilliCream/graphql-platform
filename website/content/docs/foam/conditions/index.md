---
title: "Conditions"
description: "Make a Foam step require a condition, such as a writable project, and let the build fail when an operation does not establish it."
---

A **condition** is something that must be true about a value before a step may use it. This page shows how to make `Rename` require a writable project, so that an operation that forgets the check fails to build.

In [Your First Step](../first-step.md), `RenameProject` loads a project with `GetProjectById` and passes it straight to `Rename`. That works even for a read-only project. Here you'll add a step called `CanWrite` between the lookup and the write. Your code decides at run time whether the project is writable. Foam checks at build time that every path to `Rename` goes through a check for that project.

# Requires, Ensures and Proves

A **leaf** is a step that does work itself, like `CanWrite`, and an **operation** is a step that combines other steps, like `RenameProject`.

| Attribute              | Where you put it                                                 | What the step says                             | Who makes sure                                    |
| ---------------------- | ---------------------------------------------------------------- | ---------------------------------------------- | ------------------------------------------------- |
| `[Requires<Writable>]` | On an input of a leaf or an operation                            | I need a writable project.                     | Foam checks every operation that calls the step.  |
| `[Ensures<Writable>]`  | On an operation                                                  | I guarantee a writable project when I succeed. | Foam verifies the operation's body at build time. |
| `[Proves<Writable>]`   | On a leaf or an input of a [`bool` method](#check-with-a-method) | My code checks that the project is writable.   | You test the code. Foam trusts it.                |

For the rename, you need only `Proves` on `CanWrite` and `Requires` on `Rename`. You'll use `Ensures` later to [combine checks in an operation](#guarantee-a-condition-from-an-operation). If you put `Ensures` on a leaf or `Proves` on an operation, [FOAM405](../diagnostics/foam405.md) tells you which attribute to use instead.

# Write the check

The simplest way to stop a write is to return an error from the check. `CanWrite` succeeds for a writable project and returns `AccessDenied` for a read-only one:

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

The name `Writable` appears in two places. The empty class gives the condition a name that other steps can use. The `bool` property `Project.Writable` is what your code checks in `Execute`.

`[Proves<Writable>]` tells Foam what success means: the project you passed to `CanWrite` is writable. The attribute doesn't run the check. That's the job of `Execute`.

Here, success is enough information for the caller. There's no value to return, so `CanWrite` uses `Result<Unit>` and calls `Ok()` without an argument.

# Ask for the check

Put the requirement on the step that needs it. Add `[Requires<Writable>]` to the `Project` input of `Rename` and leave the code that saves the project unchanged:

```csharp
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
```

Now look at the original operation. It passes `project` straight from the lookup to `Rename`. No step establishes `Writable` for that project:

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

A successful build tells you that `RenameProject` runs the check before the write. It can't tell you whether `CanWrite` makes the right decision. Foam verifies `Ensures` on an operation, but it trusts `Proves` on a leaf. If `CanWrite` lets a read-only project through by mistake, `RenameProject` still builds. [Test the check](../testing.md#test-a-check) with both kinds of project.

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
    [Requires<Writable>, Requires<Complete>] Project Project)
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

# Guarantee a condition from an operation

If several operations run `CanWrite` and `CanPublish` together, you can give that pair a name. `CanWriteAndPublish` guarantees that its input is both `Writable` and `Complete` when it succeeds.

Unlike the leaf `CanWrite`, this operation checks nothing itself. It uses `Ensures` instead of `Proves` so that Foam verifies both guarantees from the steps in `Execute`:

```csharp
[Step]
public sealed partial record CanWriteAndPublish(
    [Ensures<Writable>, Ensures<Complete>] Project Project)
{
    private IStep<Unit> Execute()
        => CanWrite(Project).Then(CanPublish(Project));
}
```

The caller now runs one step before `Publish`. If that step succeeds, both conditions hold for `project`:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
where CanWriteAndPublish(project)
from published in Publish(project)
select published
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => CanWriteAndPublish(project))
    .Then(project => Publish(project))
```

</Fluent>
</SyntaxTabs>

`Ensures` is optional, except in an operation that [calls itself](../composition/for-each.md#recursion). Otherwise, Foam can work out which conditions hold from the steps alone. The difference is where you find out about a missing check.

Leave out `CanPublish` and the operation can succeed without establishing `Complete`. With `[Ensures<Complete>]`, Foam reports [FOAM402](../diagnostics/foam402.md) here, on `CanWriteAndPublish`. Without it, you'd only see [FOAM401](../diagnostics/foam401.md) at each call to `Publish` that relied on this check. Restore `CanPublish` so every successful path establishes both conditions.

```csharp
[Step]
public sealed partial record CanWriteAndPublish( // FOAM402
    [Ensures<Writable>, Ensures<Complete>] Project Project)
{
    private IStep<Unit> Execute() => CanWrite(Project);
}
```

# Prove a condition on a return value

`CreateDraft` sets the writable flag itself when it creates a project. There's no need to read that flag back in a separate check. A leaf can prove a condition about the value it returns by putting `[return: Proves<Writable>]` on `Execute`:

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

`CreateDraft` proves only `Writable`. If you want to publish the draft, you still need to establish `Complete`. And because Foam trusts `Proves`, test that `CreateDraft` really does return a writable project.

For an operation, `[return: Ensures<...>]` is optional, [as it is for an input](#guarantee-a-condition-from-an-operation). If an operation loads a project, checks that it's writable and returns it, Foam can follow that project back to the caller. The caller can pass it to `Rename` without checking it again.

# Let the caller decide with When

`CanWrite` always returns `AccessDenied` for a read-only project. If one caller needs to report a different error, you can [leave the choice to the caller](../best-practices.md#return-an-error-from-the-check-or-a-bool-with-when) by returning a `bool` instead.

A step that answers `false` has succeeded too. That's why `HasWriteAccess` adds `When = true` to `Proves`: only the answer `true` proves `Writable`.

```csharp
[Step]
public readonly partial record struct HasWriteAccess(
    [Proves<Writable>(When = true)] Project Project)
{
    private bool Execute() => Project.Writable;
}
```

Test the answer before calling `Rename`. Here the operation returns `ProjectNotFound` when `allowed` is `false`. That way, someone who can't write to a project can't tell from the error whether it exists.

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
from allowed in HasWriteAccess(project)
where allowed ? Ok() : Error(new ProjectNotFound(project.Id))
from renamed in Rename(project, Name)
select renamed
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => HasWriteAccess(project)
        .Then(allowed => allowed
            ? Ok()
            : Error(new ProjectNotFound(project.Id))))
    .Then(project => Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

Test the answer in a [conditional](./branches-and-loops.md#branch-on-the-answer-of-a-check) with `allowed` or `!allowed`. You can also [combine it with another test](./branches-and-loops.md#combine-the-answer-with-another-test): `allowed && other` works, because both have to be `true`. `allowed || other` does not, because `other` alone can be enough. Foam also can't follow the answer through an operation that returns the `bool`. If you [ignore or change the answer](./losing-a-condition.md#answers-that-do-not-count), `Rename` is missing its check and you get [FOAM401](../diagnostics/foam401.md#the-answer-of-the-check-is-not-tested).

If you omit `When = true` here, `Proves` counts both answers as proof. [FOAM409](../diagnostics/foam409.md) warns you to specify which answer counts. Use `When = false` if it's the negative answer that proves your condition. The leaf must return `bool` or `Result<bool>`, also in a `Task` or a `ValueTask`, to use this option ([FOAM408](../diagnostics/foam408.md)).

## Test both answers

Foam doesn't check the code in `HasWriteAccess`. A bug that makes it return `true` for every project would still let the operation build. [Test both answers](../testing.md#test-each-answer-of-a-check-with-when): expect `true` for a writable project and `false` for a read-only one. Compare `result.Value`, since `result.IsOk` is `true` in both cases.

```csharp
public class HasWriteAccessTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Answers_whether_the_project_is_writable(bool writable)
    {
        var executor = new StepExecutor();
        var project = new Project(1, "Draft", writable);

        var result = await executor.ExecuteAsync(
            HasWriteAccess(project), TestContext.Current.CancellationToken);

        Assert.Equal(writable, result.Value);
    }
}
```

# Check with a method

A plain C# method that returns a `bool` can prove a condition too, so a check that only computes something does not have to be a step. Put `Proves` on the input that the method checks:

```csharp
public static class ProjectRules
{
    public static bool IsWritable([Proves<Writable>] this Project project)
        => project.Writable;
}
```

Only the answer `true` proves `Writable`, so there is no `When` to write. Test the call in a conditional, as you would test the answer of `HasWriteAccess`:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
where project.IsWritable()
    ? Ok()
    : Error(new AccessDenied(project.Id))
from renamed in Rename(project, Name)
select renamed
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => project.IsWritable()
        ? Ok()
        : Error(new AccessDenied(project.Id)))
    .Then(project => Rename(project, Name))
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

C# doesn't allow a type parameter in `[Proves<TProof>]`. Write `[Proves(nameof(TProof))]` instead. That tells Foam to use the type the caller supplies for `TProof`.

```csharp
public interface ICurrentUser
{
    bool Has(string permission, Project project);
}

public sealed record PermissionDenied(string Permission);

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
```

A generic leaf can return a `Result` as long as neither the value type nor the error types use its type parameter ([FOAM505](../diagnostics/foam505.md)). Here those types are `Unit` and `PermissionDenied`.

The step that needs the permission still uses `Requires`. `Export` needs `Exportable` before it turns the project into a line of text:

```csharp
[Step]
public readonly partial record struct Export(
    [Requires<Exportable>] Project Project)
{
    private string Execute() => $"{Project.Id};{Project.Name}";
}
```

Call `RequirePermission<Exportable>(project)` to check `project:export` and prove `Exportable`. Write the type argument explicitly. C# can't infer which permission you want from `project` alone ([FOAM407](../diagnostics/foam407.md)).

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
where RequirePermission<Exportable>(project)
from line in Export(project)
select line
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => RequirePermission<Exportable>(project))
    .Then(project => Export(project))
```

</Fluent>
</SyntaxTabs>

Change the type argument to `Readable` and the operation no longer builds. The check takes the right project, but it proves the wrong condition. [FOAM401](../diagnostics/foam401.md) at `Export` tells you that `Exportable` is missing:

<SyntaxTabs>
<Linq>

```csharp
from project in GetProjectById(Id)
where RequirePermission<Readable>(project)
from line in Export(project) // FOAM401
select line
```

</Linq>
<Fluent>

```csharp
GetProjectById(Id)
    .Do(project => RequirePermission<Readable>(project))
    .Then(project => Export(project)) // FOAM401
```

</Fluent>
</SyntaxTabs>

To use one check for several types of values, including structs, see [The check receives a boxed struct](../diagnostics/foam401.md#the-check-receives-a-boxed-struct).

# Compare two values

To require `Amount > 30`, give the rule a name like `LargeOrder`. The condition type doesn't hold the number `30`, so write the comparison in the leaf that proves `LargeOrder`.

To add a member to a project, you need to compare the current member count with the project's limit. Both numbers come from your application at run time. Since a condition belongs to one value, put the numbers in one record, `MemberCount`, and prove `BelowLimit` for that record:

```csharp
public sealed record MemberCount(int Current, int Limit);

public sealed class BelowLimit;

public sealed record MemberLimitReached(int Limit);

[Step]
public readonly partial record struct CanAddMember(
    [Proves<BelowLimit>] MemberCount Count)
{
    private Result<Unit> Execute()
        => Count.Current < Count.Limit
            ? Ok()
            : Error(new MemberLimitReached(Count.Limit));
}
```

`AddMember` requires `BelowLimit` on its `MemberCount` input. To keep the example short, `GetMemberLimit` returns `10` in place of a lookup, and `AddMember` returns an updated count without saving it:

```csharp
[Step]
public readonly partial record struct GetMemberLimit(int Id)
{
    private int Execute() => 10;
}

[Step]
public readonly partial record struct AddMember(
    int Id, [Requires<BelowLimit>] MemberCount Count)
{
    private MemberCount Execute()
        => Count with { Current = Count.Current + 1 };
}
```

The operation gets the current count from `CountMembers`, another step of your application. Use both numbers to create one record and pass the same `count` to `CanAddMember` and `AddMember`:

<SyntaxTabs>
<Linq>

```csharp
from current in CountMembers(Id)
from limit in GetMemberLimit(Id)
let count = new MemberCount(current, limit)
where CanAddMember(count)
from added in AddMember(Id, count)
select added
```

</Linq>
<Fluent>

```csharp
CountMembers(Id)
    .Then(current => GetMemberLimit(Id)
        .Map(limit => new MemberCount(current, limit)))
    .Do(count => CanAddMember(count))
    .Then(count => AddMember(Id, count))
```

</Fluent>
</SyntaxTabs>

Below the limit, you get a record with one more member. At or above the limit, you get `MemberLimitReached`. If you also save the change, account for another request adding a member after the check.

The name `count` matters here. If you construct the record inside `CanAddMember(...)`, Foam has no named value to attach `BelowLimit` to ([FOAM404](../diagnostics/foam404.md)). Creating a second record for `AddMember` gives you [FOAM401](../diagnostics/foam401.md), even if both numbers are identical. Only the first record passed the check.

# Special cases

- [Losing a Condition](./losing-a-condition.md) explains why a second lookup needs a fresh check and which changes to a `bool` answer make it stop counting.
- [Branches and Loops](./branches-and-loops.md) shows how to branch on a `bool` answer and where to put checks in `?:`, `ForEach` and `WhenAll`.
