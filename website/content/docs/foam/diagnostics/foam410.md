---
title: "FOAM410"
metaTitle: "FOAM410: Guarded step outside of a composition - Foam"
description: "Run a step that declares Requires in a composition that establishes its conditions."
---

FOAM410 reports a step with `Requires` used outside a composition's `Execute`. This includes requirements on inputs, enclosing scopes, and results, including ones declared by a base step. Foam checks direct runs, conversions to runnable interfaces (including operands of `??` and `??=`), delegate bindings, route handlers, and Hot Chocolate resolvers when it can see the concrete step type. Run the step in a composition that establishes its conditions, or name the assumptions when testing the step on its own.

# What you saw

```text wrap
'Projects.Write.Rename(project, name)' requires 'ProjectTracker.Writable' on input 'Project'. Foam verifies this only in the Execute of a composition. Call 'Rename' in a [Step] that establishes 'ProjectTracker.Writable' first, and run that step. Do not remove the condition from 'Rename'. See https://chillicream.com/docs/foam/diagnostics/foam410 or docs/diagnostics/foam410.md in the Foam package.
```

# A single step passed to the executor

`Projects.Write.Rename` requires `Writable` on its `Project` input. Passing `Projects.Write.Rename` straight to the executor would bypass the [permission check](../conditions/index.md#run-the-check-before-the-write).

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id, string Name, bool Writable);
public sealed record AccessDenied(int Id);
public sealed class Writable;

public interface IProjectStore
{
    Project Get(int id);
}

public static partial class Projects
{
    [Step]
    public sealed partial record GetById(int Id)
    {
        [return: Requires<Writable>]
        private Project Execute(IProjectStore store) => store.Get(Id);
    }

    [Step]
    public sealed partial record CanWrite([Ensures<Writable>] Project Project)
    {
        private static bool IsWritable([Proves<Writable>] Project project) => project.Writable;

        private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new AccessDenied(Project.Id));
    }
}

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Rename([Requires<Writable>] Project Project, string Name)
        {
            private Project Execute() => Project with { Name = Name };
        }
    }
}
```

```csharp
using System.Threading.Tasks;
using Foam;

namespace ProjectTracker;

public static class Example
{
    public static Task Run(IStepExecutor executor, Project project, string name)
        => executor.ExecuteAsync(Projects.Write.Rename(project, name)).AsTask();
}
```

Put the check and the write in a composition. Pass that composition to the executor:

```csharp
using System.Threading.Tasks;
using Foam;

namespace ProjectTracker;

[Step]
public sealed partial record RenameProject(Project Project, string Name)
{
    private IStep<Project> Execute()
        => Projects.CanWrite(Project).Then(_ => Projects.Write.Rename(Project, Name));
}

public static class Example
{
    public static Task Run(IStepExecutor executor, Project project, string name)
        => executor.ExecuteAsync(new RenameProject(project, name)).AsTask();
}
```

If `Requires` is on the step record rather than on an input, the message names the scope the step needs. In the composition, open the scope with [`Provide`](../resources/transactions.md#provide) or a wrapper that supplies it.

# A chain outside a composition

A chain built outside a composition's `Execute` is not checked, even if it starts with the right check. Move the chain into a `[Step]`, as in `RenameProject` above.

```csharp
using System.Threading.Tasks;
using Foam;

namespace ProjectTracker;

public static class Example
{
    public static Task Run(IStepExecutor executor, Project project, string name)
        => executor.ExecuteAsync(Projects.CanWrite(project).Then(_ => Projects.Write.Rename(project, name))).AsTask();
}
```

# A leaf runs another step

A leaf's `Execute` is ordinary C#. Foam cannot verify the conditions of the steps it invokes. Compose the check and the guarded step instead.

```csharp
using System.Threading.Tasks;
using Foam;

namespace ProjectTracker;

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Save(Project Project, string Name)
        {
            private async Task<Project> Execute(StepContext context)
                => (await context.InvokeAsync(Projects.Write.Rename(Project, Name))).Value;
        }
    }
}
```

# Test a guarded step on its own

Reference `Foam.Testing` and call `Assume<TCondition>()` once for each condition the step requires. Name the conditions on the step itself, not on a chain. `Assume` does not run a check; if the step gains a condition, the test fails to build until it names that condition too.

```csharp
using System.Threading.Tasks;
using Foam;
using Foam.Testing;

namespace ProjectTracker;

public static class Example
{
    public static Task Run(IStepExecutor executor, Project project, string name)
        => executor.ExecuteAsync(Projects.Write.Rename(project, name).Assume<Writable>()).AsTask();
}
```

Use `Assume` only in tests. It does not count in `Execute` or in any other member of a composition's type. See [Test a guarded step on its own](../testing.md#test-a-guarded-step-on-its-own) for a complete test.

# A Hot Chocolate resolver returns a guarded step

Hot Chocolate runs the step a resolver returns. If the step declares `Requires`, Foam reports FOAM410 at the resolver's return type, including when the step is returned in a `Task<T>` or `ValueTask<T>`. Calling `Assume` in the resolver does not count.

```csharp
using HotChocolate;
using HotChocolate.Types;

namespace ProjectTracker;

[MutationType]
internal static partial class ProjectMutations
{
    public static Projects.Write.Rename RenameProject([Service] IProjectStore store, int id, string name)
        => Projects.Write.Rename(store.Get(id), name);
}
```

```text wrap
'ProjectMutations.RenameProject' returns 'Rename', which requires 'ProjectTracker.Writable' on input 'Project'. Hot Chocolate runs the step without proving it. Return a [Step] whose Execute establishes 'ProjectTracker.Writable' first and then calls 'Rename'. Do not remove the condition from 'Rename'. See https://chillicream.com/docs/foam/diagnostics/foam410 or docs/diagnostics/foam410.md in the Foam package.
```

Return a composition instead. It establishes the condition before it calls `Projects.Write.Rename`:

```csharp
using Foam;
using HotChocolate;
using HotChocolate.Types;

namespace ProjectTracker;

[Step]
public sealed partial record RenameAfterCheck(Project Project, string Name)
{
    private IStep<Project> Execute() => Projects.CanWrite(Project).Then(_ => Projects.Write.Rename(Project, Name));
}

[MutationType]
internal static partial class ProjectMutations
{
    public static RenameAfterCheck RenameProject([Service] IProjectStore store, int id, string name)
        => new RenameAfterCheck(store.Get(id), name);
}
```

# A lookup requires a check on its result

`[return: Requires<Writable>]` on `Projects.GetById.Execute` requires a check on the project the lookup returns. This call skips that check:

```csharp
using System.Threading.Tasks;
using Foam;

namespace ProjectTracker;

public static class Example
{
    public static Task Run(IStepExecutor executor, int id)
        => executor.ExecuteAsync(Projects.GetById(id)).AsTask();
}
```

```text wrap
'Projects.GetById(id)' requires 'ProjectTracker.Writable' on its result. Foam verifies this only in the Execute of a composition. Call 'GetById' in a [Step] that checks the result, and run that step. See https://chillicream.com/docs/foam/diagnostics/foam410 or docs/diagnostics/foam410.md in the Foam package.
```

Load and check the project in the same composition. Run that composition instead of the lookup:

```csharp
using System.Threading.Tasks;
using Foam;

namespace ProjectTracker;

[Step]
public sealed partial record ReadWritableProject(int Id)
{
    private IStep<Project> Execute()
        => from project in Projects.GetById(Id)
           where Projects.CanWrite(project)
           select project;
}

public static class Example
{
    public static Task Run(IStepExecutor executor, int id)
        => executor.ExecuteAsync(new ReadWritableProject(id)).AsTask();
}
```

See [FOAM411](./foam411.md) for a missing result check inside a composition.

For a handwritten step with `RequiresResult` in `[StepContract]`, FOAM410 still rejects the direct call. A composition in the same project reports [FOAM224](./foam224.md) instead of using that contract to check the result. Declare the step with `[Step]` or move it to a referenced project before composing the check.

# Run the original step in a replacement

Only a lambda written directly in `Replace` can run the original step with its original context as received. For a method, local function, or stored delegate, name the conditions at the run, for example `step.Assume<Writable>().RunAsync(context)`.

# Limits

FOAM410 does not follow a step through `object`, reflection, or code generic over the step type. It does not check variance conversions, such as converting a sequence of concrete class steps to `IEnumerable<IStep<Project>>`, or converting a delegate that returns a concrete step to one that returns `IStep<Project>`. Foam does not follow an endpoint handler through a variable. In a composition, Foam can reject a stored step with a known concrete type, but it cannot recover the conditions after that type has been hidden behind a runnable interface.

For spreads, Foam checks arrays, spans, `List<T>`, `HashSet<T>`, standard collection interfaces, and collection builders. It does not infer what a custom `Add` method stores. It checks tuple deconstruction assignments, not deconstructing `foreach` loops, values returned by custom `Deconstruct` methods, or bindings in nested property or positional patterns. It does not check a tuple conversion when the source tuple is already nullable. Foam does not carry assumptions through stored collections or delegates. Name the assumptions where each step is converted to the runnable interface.
