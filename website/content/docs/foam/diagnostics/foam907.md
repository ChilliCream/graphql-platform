---
title: "FOAM907"
metaTitle: "FOAM907: Null scoped resource - Foam"
description: "Null scoped resource: what this Foam runtime error means and how to fix it."
---

**Null scoped resource.** This is a runtime error. Foam throws it while your code runs.

# What you saw

```text wrap
[FOAM907] Step 'Projects.FindTitle' at 'FindTitle.cs(17,40)': Cannot provide scoped resource 'Projects.ProjectSession'. The resource is null. Supply a non-null resource before entering 'Provide'. See https://chillicream.com/docs/foam/diagnostics/foam907 or docs/diagnostics/foam907.md in the Foam package.
```

# Why it fires

When a plan's `Provide` node computes a successful resource result whose value is null, Foam throws an `ArgumentNullException` before running the body. The body may require that resource through `[Scoped]`, so Foam does not enter the scope with a null value. A failed resource computation propagates its failure instead.

# How to fix it

## The resource is null when `Provide` runs

Save this example as `FindTitle.cs` in a project with the Foam generator and, with `using static Projects.Steps;` in the caller, run `await new StepExecutor().ExecuteAsync(FindTitle(null))`. The `!` suppresses the C# nullability warning but does not change the missing session passed to `Provide`.

```csharp
using Foam;
using static Foam.Flow;
using static Projects.Steps;

namespace Projects;

public sealed record ProjectSession(string Title);

[Step]
public sealed partial record ReadTitle
{
    private Result<string> Execute([Scoped] ProjectSession session) => Ok(session.Title);
}
[Step]
public sealed partial record FindTitle(ProjectSession? Session)
{
    private IStep<string> Execute() => Provide(ReadTitle(), Session!);
}
```

Check for a session before entering `Provide`. If a missing session is expected, return a declared failure instead of entering the scope. With a session, the body reads its title.

```csharp
using Foam;
using static Foam.Flow;
using static Projects.Steps;

namespace Projects;

public sealed record ProjectSession(string Title);
public sealed record SessionMissing;

[Step]
public sealed partial record ReadTitle
{
    private Result<string> Execute([Scoped] ProjectSession session) => Ok(session.Title);
}

[Step]
public sealed partial record RequireSession(ProjectSession? Session)
{
    private Result<ProjectSession> Execute() => Session is { } session ? Ok(session) : Error(new SessionMissing());
}

[Step]
public sealed partial record FindTitle(ProjectSession? Session)
{
    private IStep<string> Execute() => RequireSession(Session).Then(session => Provide(ReadTitle(), session));
}
```

A handwritten `PlanNode.Provide` has the same check when its resource node returns a successful null value. Calling `Flow.Provide` directly outside a generated composition rejects a null argument immediately with a standard `ArgumentNullException`, not FOAM907.

# Related

- [FOAM905: Missing scoped resource](./foam905.md): no enclosing scope provides the required type.
- [FOAM502: Missing scoped resource](./foam502.md): the compiler cannot find the required resource at a call site or entry point.
- [Retry work and manage resources](../resources/transactions.md): supply resources to a step with `Provide` and resolve them with `[Scoped]`.
