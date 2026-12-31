---
title: "FOAM604"
metaTitle: "FOAM604: Method that calls itself - Foam"
description: "Method that calls itself: what this Foam build error means and how to fix it."
---

**Method that calls itself.** This is a build error.

# What you saw

```text wrap
'ProjectMutations.RenameProject' calls itself and never creates the step 'RenameProject'. Give the method another name, such as 'Rename', or write 'global::ProjectTracker.Projects.Write.RenameProject(id, name)'. See https://chillicream.com/docs/foam/diagnostics/foam604 or docs/diagnostics/foam604.md in the Foam package.
```

# Why it fires

The method has the same name as the step it returns:

```csharp
using Foam;
using static Foam.Flow;
using static ProjectTracker.Projects_WriteExtensions;

namespace ProjectTracker;

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public sealed partial record RenameProject(int Id, string Name)
        {
            private Result<string> Execute() => Ok($"Project {Id} is now called {Name}");
        }
    }
}

public static class ProjectMutations
{
    public static Projects.Write.RenameProject RenameProject(int id, string name) => RenameProject(id, name);
}
```

The method on `ProjectMutations` hides the imported factory. The call on the right invokes the method itself. It never creates the step. C# accepts this code, but calling the method would cause a stack overflow.

Foam reports this for methods outside of a step, including methods that return `IStep<T>`. If Foam cannot identify a call that creates the step, the diagnostic does not suggest an exact replacement.

# How to fix it

Create a top-level step with `new`, or call a grouped step through its group. The examples below show the grouped case.

## Give the method another name

Give the method a distinct name and call the step through its group.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public sealed partial record RenameProject(int Id, string Name)
        {
            private Result<string> Execute() => Ok($"Project {Id} is now called {Name}");
        }
    }
}

public static class ProjectMutations
{
    public static Projects.Write.RenameProject Rename(int id, string name) => Projects.Write.RenameProject(id, name);
}
```

## Keep the name and qualify the call

Use the group name to distinguish the factory call from the method on `ProjectMutations`.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public sealed partial record RenameProject(int Id, string Name)
        {
            private Result<string> Execute() => Ok($"Project {Id} is now called {Name}");
        }
    }
}

public static class ProjectMutations
{
    public static Projects.Write.RenameProject RenameProject(int id, string name) => Projects.Write.RenameProject(id, name);
}
```

If the method returns a `Task<RenameProject>` and is not `async`, the message also puts the suggested expression into `Task.FromResult(...)`.

## Rename a Hot Chocolate resolver and keep its field

Hot Chocolate derives the name of a mutation field from the resolver's name. When you rename the method to avoid calling it recursively, set the field name with `[GraphQLName]` so that clients can still call `renameProject`. [Hot Chocolate runs the step](../hot-chocolate.md) that the resolver returns.

```csharp
using Foam;
using HotChocolate;
using HotChocolate.Types;
using static Foam.Flow;

namespace ProjectTracker;

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public sealed partial record RenameProject(int Id, string Name)
        {
            private Result<string> Execute() => Ok($"Project {Id} is now called {Name}");
        }
    }
}

[MutationType]
public static partial class ProjectMutations
{
    [GraphQLName("renameProject")]
    public static Projects.Write.RenameProject Rename(int id, string name) => Projects.Write.RenameProject(id, name);
}
```

# Related

- [FOAM206: Unexpected operation binding](./foam206.md): inside a step, another member hides a factory.
- [FOAM203: Endless recursion](./foam203.md): a composition calls itself and cannot return.
