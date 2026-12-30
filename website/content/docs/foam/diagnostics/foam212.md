---
title: "FOAM212"
metaTitle: "FOAM212: Helper returning a step - Foam"
description: "Helper returning a step: what this Foam build error means and how to fix it."
---

**Helper returning a step.** This is a build error.

# What you saw

```text wrap
'Projects.ReadProject' composes the result of helper 'BuildLookup'. 'ProjectQueries.BuildLookup(Id)' returns 'Foam.IStep<Projects.Project>', not a declared plan call. Compose the helper's steps directly at this call site. Do not replace the helper with another method that returns a step. See https://chillicream.com/docs/foam/diagnostics/foam212 or docs/diagnostics/foam212.md in the Foam package.
```

The message can omit the sentence about the return type. An analyzer also reports `FOAM206` at the same call, because C# binds it to a helper rather than a Foam operation. A build does not print it while the generator reports an error.

# Why it fires

The generator reads the composition's `Execute()` expression to build the plan. An ordinary helper that returns a step hides the calls inside it, so Foam cannot tell which work the plan will run or check that work's conditions and declared errors.

# How to fix it

## A helper on the composition record

A method that does its own work, such as reading from a store, can be a [private step](../writing-steps.md#write-a-step-as-a-private-method) with `=> Step(...)`. A helper that combines steps still hides those calls from Foam.

Suppose `ReadProject` defines `private IStep<Project> BuildLookup() => Steps.LoadProject(Id);` and its `Execute()` returns `BuildLookup().Map(project => project.Id)`. The build reports [FOAM201](./foam201.md) instead of `FOAM212`, with `cannot compose 'BuildLookup()'` in its message. If the helper call is the whole expression, as in `=> BuildLookup()`, the build reports both. A helper on another type reports the same when you call it by its short name through `using static`. The suggestion in `FOAM201` to move work into a leaf does not apply to `BuildLookup`: it only calls another step.

Call `LoadProject(Id)` directly and keep the `Map` in place. If the helper call is inside a conditional branch, replace it inside that branch.

```csharp
using Foam;
using static Projects.Steps;

namespace Projects;

public sealed record Project(int Id);

[Step]
public sealed partial record LoadProject(int Id)
{
    private Result<Project> Execute() => Flow.Ok(new Project(Id));
}

[Step]
public sealed partial record ReadProject(int Id)
{
    private IStep<int> Execute() => LoadProject(Id).Map(project => project.Id);
}
```

## A qualified helper on another type

Suppose `ProjectQueries` defines `public static IStep<Project> BuildLookup(int id) => Steps.LoadProject(id);` and `Execute()` returns `ProjectQueries.BuildLookup(Id)`. The build reports `FOAM212` for that call.

Compose the factory call itself, passing it the same input.

```csharp
using Foam;
using static Projects.Steps;

namespace Projects;

public sealed record Project(int Id);

[Step]
public sealed partial record LoadProject(int Id)
{
    private Result<Project> Execute() => Flow.Ok(new Project(Id));
}

[Step]
public sealed partial record ReadProject(int Id)
{
    private IStep<Project> Execute() => LoadProject(Id);
}
```

# What not to do

Do not move the calls into another helper or a `Step(...)` lambda. Keep them in the composition's `Execute` method.

# Related

- [FOAM201: Unrecognized plan construct](./foam201.md): the expression has no supported plan form, such as a call to a helper on the composition record.
- [FOAM206: Unexpected operation binding](./foam206.md): the analyzer can report this alongside `FOAM212` at the same call.
- [FOAM210: Unknown step](./foam210.md): no visible Foam factory matches the call.
- [FOAM211: Statements before composition return](./foam211.md): the composition needs one return expression.
- [FOAM213: Dynamically built step](./foam213.md): if runtime data determines the shape of the work, move it into a leaf, not a step-returning helper.
- [FOAM214: Indirect step value](./foam214.md): the step comes from storage rather than a visible plan expression.
- [Composition](../composition/index.md): write the plan as a single expression.
