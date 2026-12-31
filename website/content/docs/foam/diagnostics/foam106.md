---
title: "FOAM106"
metaTitle: "FOAM106: Factory parameter name collision - Foam"
description: "Factory parameter name collision: what this Foam build error means and how to fix it."
---

**Factory parameter name collision.** This is a build error.

# What you saw

```text wrap
Inputs 'projectId' and 'ProjectId' of 'CheckProjectMatch' collide. Both generate 'projectId'. Rename 'projectId' to a name that generates a distinct factory parameter and update its uses. See https://chillicream.com/docs/foam/diagnostics/foam106 or docs/diagnostics/foam106.md in the Foam package.
```

# Why it fires

Foam names each generated factory parameter by lowercasing only the first character of its positional input name and escaping a C# keyword if needed. When two inputs produce the same name, the factory cannot declare a distinct parameter for each input. The C# compiler can also report `CS0100` on the duplicate parameter in the generated factory.

# How to fix it

## Two inputs differ only in the case of the first character

`ProjectId` and `projectId` both become the factory parameter `projectId`.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public static partial class Projects
{
    [Step]
    public sealed partial record CheckProjectMatch(int ProjectId, int projectId)
    {
        private Result<bool> Execute() => Ok(ProjectId == projectId);
    }
}
```

Rename the second input to `ExpectedProjectId` and update its use in `Execute`. The generated parameters are now `projectId` and `expectedProjectId`.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public static partial class Projects
{
    [Step]
    public sealed partial record CheckProjectMatch(int ProjectId, int ExpectedProjectId)
    {
        private Result<bool> Execute() => Ok(ProjectId == ExpectedProjectId);
    }
}
```

# Related

- [FOAM105: Non-value step input](./foam105.md): an input uses a by-reference or `params` modifier.
- [FOAM204: Unmatched step argument](./foam204.md): no input matches the argument supplied at the call.
- [FOAM404: Unnamed postcondition argument](./foam404.md): the call does not pass a named value to an input with `Proves` or `Ensures`.
- [FOAM508: Omitted wrapper child](./foam508.md): the call omits the wrapper's child step.
- [Your first Foam step](../first-step.md): declare inputs on the step record.
