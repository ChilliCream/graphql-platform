---
title: "FOAM411"
metaTitle: "FOAM411: Unchecked result - Foam"
description: "Unchecked result: what this Foam build error means and how to fix it."
---

**Unchecked result.** This build error points to a step call whose result must be checked before the composition succeeds.

# What you saw

```text wrap
'Projects.GetById(Id)' requires 'Authorized' on its result before 'GetProject' succeeds. The successful path 'select project' at line 33 does not establish it. Pass the result to a check that proves 'Authorized'. To leave the check to the caller, write '[return: Requires<Authorized>]' on 'Execute' of 'GetProject'. Do not remove the condition from 'Projects.GetById'. See https://chillicream.com/docs/foam/diagnostics/foam411 or docs/diagnostics/foam411.md in the Foam package.
```

# Why it fires

`[return: Requires<Authorized>]` on `Execute` tells Foam that the caller must establish `Authorized` on the returned value. The diagnostic points to a path that succeeds without doing so. Checking another value does not count, even if it has the same type. Projecting the result to a new value does not remove the requirement.
Foam suggests adding a return requirement only if the operation returns the loaded value on every path where that check is still due; an existing return requirement covers only the values the operation returns.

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
