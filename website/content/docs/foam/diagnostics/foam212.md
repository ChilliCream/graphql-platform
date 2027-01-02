---
title: "FOAM212"
metaTitle: "FOAM212: Helper returning a step - Foam"
description: "Helper returning a step: what this Foam build error means and how to fix it."
---

**Helper returning a step.** This is a build error.

# What you saw

```text wrap
'ProjectTracker.ReadProject' composes the result of helper 'BuildLookup'. 'ProjectQueries.BuildLookup(Id)' returns 'Foam.IStep<ProjectTracker.Project>', not a declared plan call. Make it a private method of this record, or a '[Step]' record. See https://chillicream.com/docs/foam/diagnostics/foam212 or docs/diagnostics/foam212.md in the Foam package.
```

The message can omit the sentence about the return type.

# Why it fires

Foam reads the composition to build its plan. A method on another type or a non-private method on the operation cannot be part of that plan.

# How to fix it

For work that belongs to this operation alone, declare a private `IStep<T>` or `Result<T>` method on the operation, as shown in [Write steps](../writing-steps.md). If the method is already private but returns a concrete step record, change its return type to `IStep<T>`, where `T` is the value the step produces. For a delegate, replace the delegate with a private method or compose the step it returns directly. If two operations need the same work, declare a `[Step]` record and call it from both.

You can also compose the steps directly. For example, if `ProjectQueries.BuildLookup(Id)` just returns `Projects.GetById(Id)`, use the factory call itself:

```csharp
using Foam;

namespace ProjectTracker;

public sealed record Project(int Id);

public static partial class Projects
{
    [Step]
    public sealed partial record GetById(int Id)
    {
        private Result<Project> Execute() => Flow.Ok(new Project(Id));
    }
}

[Step]
public sealed partial record ReadProject(int Id)
{
    private IStep<Project> Execute() => Projects.GetById(Id);
}
```

# Related

- [FOAM201: Unrecognized plan construct](./foam201.md): the expression has no supported plan form.
- [FOAM211: Statements before composition return](./foam211.md): the composition needs one return expression.
- [FOAM231: Private method that cannot be part of a plan](./foam231.md): the method has an unsupported form or is used outside its plan.
