---
title: "FOAM410"
metaTitle: "FOAM410: Guarded step outside of a composition - Foam"
description: "Run a step that declares Requires in a composition that establishes its conditions."
---

FOAM410 reports uses of a step with `Requires` outside a composition's `Execute` when Foam sees the concrete step type at a direct run, a conversion to a runnable interface, or a delegate binding. Run the step in a composition that establishes its conditions, or name the assumptions when testing the step on its own.

# What you saw

```text wrap
'Rename(project, name)' requires 'Projects.Writable' on input 'Project'. Foam verifies this only in the Execute of a composition. Call 'Rename' in a [Step] that establishes 'Projects.Writable' first, and run that step. Do not remove the condition from 'Rename'. See https://chillicream.com/docs/foam/diagnostics/foam410 or docs/diagnostics/foam410.md in the Foam package.
```

# A single step passed to the executor

`Rename` requires `Writable` on its `Project` input. Passing the step straight to the executor makes it runnable without a check.

```csharp
using Foam;
using static Foam.Flow;
using static Projects.Steps;

namespace Projects;

public sealed record Project(int Id, string Name, bool Writable);
public sealed record AccessDenied(int Id);
public sealed class Writable;

[Step]
public readonly partial record struct CanWrite([Proves<Writable>] Project Project)
{
    private Result<Unit> Execute() => Project.Writable ? Ok() : Error(new AccessDenied(Project.Id));
}

[Step]
public readonly partial record struct Rename([Requires<Writable>] Project Project, string Name)
{
    private Project Execute() => Project with { Name = Name };
}
```

```csharp
using System.Threading.Tasks;
using Foam;
using static Projects.Steps;

namespace Projects;

public static class Example
{
    public static Task Run(IStepExecutor executor, Project project, string name)
        => executor.ExecuteAsync(Rename(project, name)).AsTask();
}
```

Put the check and the write in a composition. Pass that composition to the executor:

```csharp
using System.Threading.Tasks;
using Foam;
using static Projects.Steps;

namespace Projects;

[Step]
public sealed partial record RenameProject(Project Project, string Name)
{
    private IStep<Project> Execute()
        => CanWrite(Project).Then(_ => Rename(Project, Name));
}

public static class Example
{
    public static Task Run(IStepExecutor executor, Project project, string name)
        => executor.ExecuteAsync(RenameProject(project, name)).AsTask();
}
```

If `Requires` is on the step record rather than on an input, the message names the scope the step needs. In the composition, open the scope with [`Provide`](../resources/transactions.md#provide) or a wrapper that supplies it.

# A chain outside a composition

A chain built outside a composition's `Execute` is not checked, even if it starts with the right check. Move the chain into a `[Step]`, as in `RenameProject` above.

```csharp
using System.Threading.Tasks;
using Foam;
using static Projects.Steps;

namespace Projects;

public static class Example
{
    public static Task Run(IStepExecutor executor, Project project, string name)
        => executor.ExecuteAsync(CanWrite(project).Then(_ => Rename(project, name))).AsTask();
}
```

# A leaf runs another step

A leaf's `Execute` is ordinary C#. Foam cannot verify the conditions of the steps it invokes. Compose the check and the guarded step instead.

```csharp
using System.Threading.Tasks;
using Foam;
using static Projects.Steps;

namespace Projects;

[Step]
public readonly partial record struct Save(Project Project, string Name)
{
    private async Task<Project> Execute(StepContext context)
        => (await context.InvokeAsync(Rename(Project, Name))).Value;
}
```

# Test a guarded step on its own

Reference `Foam.Testing` and call `Assume<TCondition>()` once for each condition the step requires. Name the conditions on the step itself, not on a chain. `Assume` does not run a check; if the step gains a condition, the test fails to build until it names that condition too.

```csharp
using System.Threading.Tasks;
using Foam;
using Foam.Testing;
using static Projects.Steps;

namespace Projects;

public static class Example
{
    public static Task Run(IStepExecutor executor, Project project, string name)
        => executor.ExecuteAsync(Rename(project, name).Assume<Writable>()).AsTask();
}
```

Use `Assume` only in tests. It does not count in `Execute` or in any other member of a composition's type. See [Test a guarded step on its own](../testing.md#test-a-guarded-step-on-its-own) for a complete test.

# Run the original step in a replacement

Only a lambda written directly in `Replace` can run the original step with its original context as received. For a method, local function, or stored delegate, name the conditions at the run, for example `step.Assume<Writable>().RunAsync(context)`.

# Limits

FOAM410 does not follow a step through `object`, reflection, or code generic over the step type. It does not check variance conversions, such as converting a sequence of concrete class steps to `IEnumerable<IStep<Project>>`, or converting a delegate that returns a concrete step to one that returns `IStep<Project>`. A step from a member of another class is not checked again in the composition that uses it.

For spreads, Foam checks arrays, spans, `List<T>`, `HashSet<T>`, standard collection interfaces, and collection builders. It does not infer what a custom `Add` method stores. It checks tuple deconstruction assignments, not deconstructing `foreach` loops, values returned by custom `Deconstruct` methods, or bindings in nested property or positional patterns. It does not check a tuple conversion when the source tuple is already nullable. Foam does not carry assumptions through stored collections or delegates. Name the assumptions where each step is converted to the runnable interface.
