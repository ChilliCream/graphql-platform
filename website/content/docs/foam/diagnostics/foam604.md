---
title: "FOAM604"
metaTitle: "FOAM604: Method that calls itself - Foam"
description: "Method that calls itself: what this Foam build error means and how to fix it."
---

**Method that calls itself.** This is a build error.

# What you saw

```text wrap
'ProjectMutations.RenameProject' calls itself and never creates the step 'RenameProject'. Give the method another name, such as 'Rename', or write 'Projects.Steps.RenameProject(id, name)'. See https://chillicream.com/docs/foam/diagnostics/foam604 or docs/diagnostics/foam604.md in the Foam package.
```

# Why it fires

The method has the same name as the step it returns:

```csharp
using Foam;
using static Foam.Flow;
using static Projects.Steps;

namespace Projects;

[Step]
public sealed partial record RenameProject(int Id, string Name)
{
    private Result<string> Execute() => Ok($"Project {Id} is now called {Name}");
}

public static class ProjectMutations
{
    public static RenameProject RenameProject(int id, string name) => RenameProject(id, name);
}
```

The call on the right is meant to create the step. For that, Foam generates a method `RenameProject` in the class `Projects.Steps`, called the factory, and `using static Projects.Steps;` lets you call it by its short name.

But C# looks for a name in the class around the call first, and only then in the `using static` imports. The class has a method `RenameProject`, so C# picks that one: the method calls itself, again and again, and never returns. C# accepts this code. Without FOAM604, the first call would end the process with a stack overflow.

Foam reports this for methods outside of a step. That includes a method that returns the interface `IStep<T>`, but if Foam cannot tell which step you meant, the message names no factory.

# How to fix it

## Give the method another name

No other member is called `RenameProject` now, so the short name means the factory.

```csharp
using Foam;
using static Foam.Flow;
using static Projects.Steps;

namespace Projects;

[Step]
public sealed partial record RenameProject(int Id, string Name)
{
    private Result<string> Execute() => Ok($"Project {Id} is now called {Name}");
}

public static class ProjectMutations
{
    public static RenameProject Rename(int id, string name) => RenameProject(id, name);
}
```

## Keep the name and call the factory by its full name

`Projects` is the namespace of the step, and `Steps` is the generated class that holds its factory.

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

[Step]
public sealed partial record RenameProject(int Id, string Name)
{
    private Result<string> Execute() => Ok($"Project {Id} is now called {Name}");
}

public static class ProjectMutations
{
    public static RenameProject RenameProject(int id, string name) => Projects.Steps.RenameProject(id, name);
}
```

If the method returns a `Task<RenameProject>` and is not `async`, the message also puts the factory call into `Task.FromResult(...)`.

## Rename a Hot Chocolate resolver and keep its field

In a Hot Chocolate mutation class, the name of the method is also the name of the GraphQL field. If you rename the method, set the name of the field with `[GraphQLName]`, so that clients still find `renameProject`. Today, Hot Chocolate runs a step that a query resolver returns. Support for mutations is still planned.

```csharp
using Foam;
using HotChocolate;
using HotChocolate.Types;
using static Foam.Flow;
using static Projects.Steps;

namespace Projects;

[Step]
public sealed partial record RenameProject(int Id, string Name)
{
    private Result<string> Execute() => Ok($"Project {Id} is now called {Name}");
}

[MutationType]
public static partial class ProjectMutations
{
    [GraphQLName("renameProject")]
    public static RenameProject Rename(int id, string name) => RenameProject(id, name);
}
```

# Related

- [FOAM206: Unexpected operation binding](./foam206.md): inside a step, another member hides a factory.
- [FOAM203: Endless recursion](./foam203.md): a composition calls itself and cannot return.
