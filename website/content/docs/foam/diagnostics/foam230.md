---
title: "FOAM230"
metaTitle: "FOAM230: Branches without a common type - Foam"
description: "Why C# needs a common type for the branches of a step and how to give it one with Ok."
---

**Branches without a common type.** FOAM230 is a build error that shows which step to wrap in `Ok(...)` so C# can type a conditional or switch in a composition.

# What you saw

```text wrap
C# finds no common type for 'Projects.GetById(Id)' and 'Error(new Archived())' in 'ProjectTracker.ReadProject'. Wrap the step in Ok: 'Ok(Projects.GetById(Id))'. See https://chillicream.com/docs/foam/diagnostics/foam230 or docs/diagnostics/foam230.md in the Foam package.
```

# Why it fires

A step and `Error(...)` have different types. Two different steps can also have different types even when they both return the same value type. C# needs a type that every arm can convert to.

# How to fix it

Wrap the step named in the message in `Ok(...)`. This gives C# a common `Result<T>` type for the arms. Foam still runs only the arm that the condition or switch selects.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id);
public sealed record Archived;

public static partial class Projects
{
    [Step]
    public sealed partial record GetById(int Id)
    {
        private Project Execute() => new(Id);
    }
}

[Step]
public sealed partial record ReadProject(int Id)
{
    private IStep<Project> Execute() => Id > 0 ? Projects.GetById(Id) : Error(new Archived());
}
```

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id);
public sealed record Archived;

public static partial class Projects
{
    [Step]
    public sealed partial record GetById(int Id)
    {
        private Project Execute() => new(Id);
    }
}

[Step]
public sealed partial record ReadProject(int Id)
{
    private IStep<Project> Execute() => Id > 0 ? Ok(Projects.GetById(Id)) : Error(new Archived());
}
```

If one arm already gives C# the common type, leave the step as it is. For example, `Id > 0 ? Projects.GetById(Id) : Ok(new Project(0))` needs no extra `Ok(...)`.

When several branches in one chain, query or call need `Ok(...)`, C# can report only its own error, such as CS0411, without FOAM230. A nullable warning in a branch can hide FOAM230 too. In each of these branches, wrap one step in `Ok(...)`.
