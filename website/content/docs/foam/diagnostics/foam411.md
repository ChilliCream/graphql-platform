---
title: "FOAM411"
metaTitle: "FOAM411: Unchecked result - Foam"
description: "Unchecked result: what this Foam build error means and how to fix it."
---

**Unchecked result.** This build error points to a step call whose result must be checked before the composition succeeds.

# What you saw

```text wrap
'Projects.GetById(Id)' requires 'Authorized' on its result before 'GetProject' succeeds. The successful path 'select project' at line 33 does not establish it. Pass the result to a check that proves 'Authorized'. To leave the check to the caller, write '[return: Requires<Authorized>]' on 'Execute' of 'GetProject'. Do not remove the condition from 'ProjectTracker.Projects.GetById'. See https://chillicream.com/docs/foam/diagnostics/foam411 or docs/diagnostics/foam411.md in the Foam package.
```

# Why it fires

`[return: Requires<Authorized>]` on `Execute` tells Foam that the caller must establish `Authorized` on the returned value. The diagnostic points to a path that succeeds without doing so. Checking another value does not count, even if it has the same type. Projecting the result to a new value does not remove the requirement.
Foam suggests adding a return requirement only if the operation returns the loaded value on every path where that check is still due; an existing return requirement covers only the values the operation returns.

If a step in `When` can succeed and establish the condition on the lookup result, the message can point to the path that skips that step. Look at what happens when the condition in `When` is false. For long expressions, such as a nested `OrNull` call, the message shows the start of the expression and its line number.

If a lookup and its wrapper require the same check on the same result, Foam reports the lookup rather than repeating the message at the wrapper. A [FOAM404](./foam404.md) on an unnamed check argument does not hide missing checks on lookup results.

A recovery handler keeps the checks that were pending when the failed computation started. It does not inherit checks on values loaded inside that computation.

# How to fix it

Pass the loaded value to a check on every successful path. Here, `Projects.CheckAccess(project)` establishes `Authorized` before `GetProject` returns the project.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id, bool CanRead);
public sealed record AccessDenied(int Id);
public sealed class Authorized;

public static partial class Projects
{
    [Step]
    public sealed partial record GetById(int Id)
    {
        [return: Requires<Authorized>]
        private Project Execute() => new(Id, true);
    }

    [Step]
    public sealed partial record CheckAccess([Ensures<Authorized>] Project Project)
    {
        private IStep<Unit> Execute() => IsAuthorized(Project) ? Ok() : Error(new AccessDenied(Project.Id));

        private static bool IsAuthorized([Proves<Authorized>] Project project) => project.CanRead;
    }
}

[Step]
public sealed partial record GetProject(int Id)
{
    private IStep<Project> Execute()
        => from project in Projects.GetById(Id)
           where Projects.CheckAccess(project)
           select project;
}
```

If the composition returns the loaded value and the caller should perform the check instead, put `[return: Requires<Authorized>]` on the composition's own `Execute`. Do not remove the lookup's attribute to silence the error.

## When the lookup can return null

A nullable result needs its check only where it has a value. If a lookup returns `Project?`, write `where project is null ? Ok() : Projects.CheckAccess(project)` to skip the check only when there is no project.

Foam also recognizes `is not null`, empty property patterns, type patterns that match every non-null value, and built-in or synthesized record null comparisons, including negations, `&&`, `||`, and `When` guards; a switch arm receives only null if it matches only null or follows an unguarded arm that matches every non-null value.

See [conditions](../conditions/index.md) for the ways to establish a condition.

# The caller checks the record

If the check already runs elsewhere, find out which record it covers before adding another check. The following examples use [the task lookup and permission check](../conditions/index.md#ask-for-a-check-on-a-result) from the project tracker.

`GetTask` returns the task, but Foam can't tell from this operation that its caller will check it:

```csharp
[Step]
public sealed partial record GetTask(int Id)
{
    private IStep<ProjectTask> Execute() => ProjectTasks.GetById(Id); // FOAM411
}
```

Put the requirement on `Execute` of `GetTask` too. Now the caller must check the returned task:

```csharp
[Step]
public sealed partial record GetTask(int Id)
{
    [return: Requires<Authorized>]
    private IStep<ProjectTask> Execute() => ProjectTasks.GetById(Id);
}
```

```csharp
from task in new GetTask(Id)
where ProjectTasks.CanRead(task)
select task.Title
```

A message, endpoint or resolver can't leave the check to its caller. Nobody checks the result on the way out. Run an operation that checks the task itself ([FOAM603](./foam603.md) for a message, [FOAM410](./foam410.md) for a direct call).

# The check covers a parent record

Suppose anyone who can read a task can also read its comments. A check on the task doesn't prove `Authorized` on the comments. This lookup asks for a check the operation doesn't need:

```csharp
public static partial class Comments
{
    [Step]
    public readonly partial record struct GetByTaskId(int TaskId)
    {
        [return: Requires<Authorized>]
        private string[] Execute(IReadOnlyDictionary<int, string[]> comments)
            => comments[TaskId];
    }
}
```

```csharp
from task in ProjectTasks.GetById(Id)
where ProjectTasks.CanRead(task)
select Comments.GetByTaskId(task.Id) // FOAM411
```

Replace the lookup with one that takes the checked task. Require `Authorized` on that input, not on the comments. If the check runs later, move it before the lookup only if the caller still gets the same errors.

```csharp
public static partial class Comments
{
    [Step]
    public readonly partial record struct GetByTask(
        [Requires<Authorized>] ProjectTask Task)
    {
        private string[] Execute(IReadOnlyDictionary<int, string[]> comments)
            => comments[Task.Id];
    }
}
```

```csharp
from task in ProjectTasks.GetById(Id)
where ProjectTasks.CanRead(task)
select Comments.GetByTask(task)
```

# A background job has no user

A job that builds a search index runs as the system. It has no signed-in user whose permission it can check. The lookup still requires `Authorized`:

```csharp
from task in ProjectTasks.GetById(Id) // FOAM411
select task.Title
```

If the system may read every task, give that permission a step of its own. Use it only in the background job. This step grants access without testing anything, so it must never run on behalf of a user:

```csharp
internal static partial class Authorization
{
    [Step]
    internal readonly partial record struct TrustSystem([Proves<Authorized>] ProjectTask Task)
    {
        private void Execute() { }
    }
}
```

```csharp
from task in ProjectTasks.GetById(Id)
where Authorization.TrustSystem(task)
select task.Title
```

# The lookup only supplies context

If none of these cases fits, check whether the lookup should ask for a permission at all. For example, an operation may need the signed-in user's name to record who made a change. The application already knows who signed in. There's no account for the caller to choose:

```csharp
public sealed record SignedInUser(string Name);

public static partial class Users
{
    [Step]
    public readonly partial record struct GetCurrent
    {
        [return: Requires<Authorized>]
        private SignedInUser Execute(SignedInUser user) => user;
    }
}
```

```csharp
from user in Users.GetCurrent() // FOAM411
select user.Name
```

Remove the attribute from that lookup. Do the same for data that everybody may read. Don't keep a second version of a protected lookup without the attribute, or add a second permission check just to make the build pass.

```csharp
public static partial class Users
{
    [Step]
    public readonly partial record struct GetCurrent
    {
        private SignedInUser Execute(SignedInUser user) => user;
    }
}
```

See [Make a lookup ask for its check](../best-practices.md#make-a-lookup-ask-for-its-check) for how to choose which lookups to mark.
