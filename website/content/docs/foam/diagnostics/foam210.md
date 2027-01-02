---
title: "FOAM210"
metaTitle: "FOAM210: Unknown step - Foam"
description: "Unknown step: what this Foam build error means and how to fix it."
---

**Unknown step.** This is a build error.

# What you saw

```text wrap
No step named 'LoadTtile'. Write 'global::ProjectTracker.Projects.LoadTitle(...)'. See https://chillicream.com/docs/foam/diagnostics/foam210 or docs/diagnostics/foam210.md in the Foam package.
```

Foam may suggest a spelling, show how to import or qualify a factory, or list candidates without picking one. It can also report the full call without a suggestion:

```text wrap
'Invoices.LoadTitle(Id)' in 'App.ShowTitle' does not name a known step. No visible Foam factory matches 'Invoices.LoadTitle'. Call the intended '[Step]' record as '<Group>.<Step>(...)' or create it with 'new'. Do not substitute an arbitrary helper that returns 'IStep<T>'. See https://chillicream.com/docs/foam/diagnostics/foam210 or docs/diagnostics/foam210.md in the Foam package.
```

# Why it fires

Foam cannot match a call in a composition to a visible step factory or a step constructor. Without a match, it cannot build that part of the plan or check the called step's inputs and errors.

# How to fix it

Keep this `Projects` declaration in a separate source file for the grouped title examples. Compile each version of `ShowTitle` separately.

```csharp
using Foam;

namespace ProjectTracker;

public static partial class Projects
{
    [Step]
    public sealed partial record LoadTitle(int Id)
    {
        private Result<string> Execute() => Flow.Ok($"Project {Id}");
    }
}
```

## The factory name is misspelled

The method name in this call is misspelled.

```csharp
using Foam;
using static ProjectTracker.ProjectsExtensions;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => LoadTtile(Id);
}
```

Use the name and casing from the factory signature.

```csharp
using Foam;
using ProjectTracker;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => Projects.LoadTitle(Id);
}
```

## The factory is not imported

A bare call to `LoadTitle` does not name its group.

```csharp
using Foam;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => LoadTitle(Id);
}
```

Import the namespace and call `Projects.LoadTitle(Id)`. For a shared operator such as `Transaction`, import `ProjectTracker.OperatorsExtensions` with `using static` to use the short name.

```csharp
using Foam;
using ProjectTracker;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => Projects.LoadTitle(Id);
}
```

## Two groups have a step with the same name

[Steps in different groups can share a name](../composition/index.md). Neither factory is in scope here, so Foam lists the two candidates.

```csharp
using Foam;

namespace Tracker
{
    public sealed record Project(int Id, bool Writable);
    public sealed record ProjectLocked(int Id);

    public static partial class Projects
    {
        [Step]
        public sealed partial record CanWrite(Project Project)
        {
            private Result<Unit> Execute()
                => Project.Writable ? Flow.Ok() : Flow.Error(new ProjectLocked(Project.Id));
        }
    }
}

namespace PlanningData
{
    public sealed record Initiative(int Id, bool Writable);
    public sealed record InitiativeLocked(int Id);

    public static partial class Initiatives
    {
        [Step]
        public sealed partial record CanWrite(Initiative Initiative)
        {
            private Result<Unit> Execute()
                => Initiative.Writable ? Flow.Ok() : Flow.Error(new InitiativeLocked(Initiative.Id));
        }
    }
}

namespace Planning
{
    [Step]
    public sealed partial record CheckInitiative(PlanningData.Initiative Initiative)
    {
        private IStep<Unit> Execute() => CanWrite(Initiative);
    }
}
```

```text wrap
No step named 'CanWrite'. Candidates: 'global::PlanningData.Initiatives.CanWrite(Initiative)', 'global::Tracker.Projects.CanWrite(Project)'. See https://chillicream.com/docs/foam/diagnostics/foam210 or docs/diagnostics/foam210.md in the Foam package.
```

Call `Initiatives.CanWrite` to check the initiative.

```csharp
using Foam;
using Tracker;
using PlanningData;

namespace Tracker
{
    public sealed record Project(int Id, bool Writable);
    public sealed record ProjectLocked(int Id);

    public static partial class Projects
    {
        [Step]
        public sealed partial record CanWrite(Project Project)
        {
            private Result<Unit> Execute()
                => Project.Writable ? Flow.Ok() : Flow.Error(new ProjectLocked(Project.Id));
        }
    }
}

namespace PlanningData
{
    public sealed record Initiative(int Id, bool Writable);
    public sealed record InitiativeLocked(int Id);

    public static partial class Initiatives
    {
        [Step]
        public sealed partial record CanWrite(Initiative Initiative)
        {
            private Result<Unit> Execute()
                => Initiative.Writable ? Flow.Ok() : Flow.Error(new InitiativeLocked(Initiative.Id));
        }
    }
}

namespace Planning
{
    [Step]
    public sealed partial record CheckInitiative(PlanningData.Initiative Initiative)
    {
        private IStep<Unit> Execute() => Initiatives.CanWrite(Initiative);
    }
}
```

If several other steps would take the arguments, or none does, you get only the C# error.

## A nearer import hides the step

Both groups have an imported factory here, but `using static PlanningData.InitiativesExtensions;` is inside `namespace Planning`. C# uses the nearest import that has the name, so it never looks at `Projects.CanWrite` and reports CS1503.

```csharp
using Foam;
using static Tracker.ProjectsExtensions;

namespace Tracker
{
    public sealed record Project(int Id, bool Writable);
    public sealed record ProjectLocked(int Id);

    public static partial class Projects
    {
        [Step]
        public sealed partial record CanWrite(Project Project)
        {
            private Result<Unit> Execute()
                => Project.Writable ? Flow.Ok() : Flow.Error(new ProjectLocked(Project.Id));
        }
    }
}

namespace PlanningData
{
    public sealed record Initiative(int Id, bool Writable);
    public sealed record InitiativeLocked(int Id);

    public static partial class Initiatives
    {
        [Step]
        public sealed partial record CanWrite(Initiative Initiative)
        {
            private Result<Unit> Execute()
                => Initiative.Writable ? Flow.Ok() : Flow.Error(new InitiativeLocked(Initiative.Id));
        }
    }
}

namespace Planning
{
    using static PlanningData.InitiativesExtensions;

    [Step]
    public sealed partial record CheckProject(Tracker.Project Project)
    {
        private IStep<Unit> Execute() => CanWrite(Project);
    }
}
```

```text wrap
'CanWrite' is also declared in 'Tracker', but a nearer 'using static' hides it. Put both imports in the same place or write 'global::Tracker.Projects.CanWrite(...)'. See https://chillicream.com/docs/foam/diagnostics/foam210 or docs/diagnostics/foam210.md in the Foam package.
```

Import the groups and use `Projects.CanWrite` so the call names the right check.

```csharp
using Foam;
using Tracker;
using PlanningData;

namespace Tracker
{
    public sealed record Project(int Id, bool Writable);
    public sealed record ProjectLocked(int Id);

    public static partial class Projects
    {
        [Step]
        public sealed partial record CanWrite(Project Project)
        {
            private Result<Unit> Execute()
                => Project.Writable ? Flow.Ok() : Flow.Error(new ProjectLocked(Project.Id));
        }
    }
}

namespace PlanningData
{
    public sealed record Initiative(int Id, bool Writable);
    public sealed record InitiativeLocked(int Id);

    public static partial class Initiatives
    {
        [Step]
        public sealed partial record CanWrite(Initiative Initiative)
        {
            private Result<Unit> Execute()
                => Initiative.Writable ? Flow.Ok() : Flow.Error(new InitiativeLocked(Initiative.Id));
        }
    }
}

namespace Planning
{
    [Step]
    public sealed partial record CheckProject(Tracker.Project Project)
    {
        private IStep<Unit> Execute() => Projects.CanWrite(Project);
    }
}
```

## The call names the wrong group

`Invoices` does not declare the project lookup.

```csharp
using Foam;
using ProjectTracker;

namespace App;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => Invoices.LoadTitle(Id);
}
```

Use the group that declares the step.

```csharp
using Foam;
using ProjectTracker;

namespace App;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => Projects.LoadTitle(Id);
}
```

## Several suggestions are possible

For this example, add a second `LoadTitle` leaf in a separate file alongside the `Projects` leaf.

```csharp
using Foam;

namespace Archive;

public static partial class Documents
{
    [Step]
    public sealed partial record LoadTitle(int Id)
    {
        private Result<string> Execute() => Flow.Ok($"Archived project {Id}");
    }
}
```

Neither factory is in scope for the bare call. Foam lists both as candidates rather than choosing one.

```csharp
using Foam;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => LoadTitle(Id);
}
```

Name the group you intend to use. This version reads the archive title.

```csharp
using Foam;
using Archive;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => Documents.LoadTitle(Id);
}
```

## The step has not been declared

These two blocks are independent of the title examples. There is no `FormatInvoiceLabel` step in the first block.

```csharp
using Foam;

namespace Billing;

[Step]
public sealed partial record ShowInvoice(int Number)
{
    private IStep<string> Execute() => Invoices.FormatInvoiceLabel(Number);
}
```

Declare the missing work as a `[Step]` leaf and call its generated factory.

```csharp
using Foam;

namespace Billing;

public static partial class Invoices
{
    [Step]
    public sealed partial record FormatInvoiceLabel(int Number)
    {
        private Result<string> Execute() => Flow.Ok($"Invoice #{Number}");
    }
}

[Step]
public sealed partial record ShowInvoice(int Number)
{
    private IStep<string> Execute() => Invoices.FormatInvoiceLabel(Number);
}
```

## A type alias hides the factory from Foam

An alias for `ProjectTracker.Projects` does not bring its extension methods into scope.

```csharp
using Foam;
using Lookup = ProjectTracker.Projects;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => Lookup.LoadTitle(Id);
}
```

Import `ProjectTracker` and call the factory through its group.

```csharp
using Foam;
using ProjectTracker;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => Projects.LoadTitle(Id);
}
```

## A top-level step is called without `new`

```text wrap
'LoadTitle' is a top-level step and has no factory method. Write 'new ProjectTracker.LoadTitle(...)'. See https://chillicream.com/docs/foam/diagnostics/foam210 or docs/diagnostics/foam210.md in the Foam package.
```

Create a top-level step with `new`. In this example, `LoadTitle(Id)` gives FOAM210 because `LoadTitle` is a record, not a factory method:

```csharp
using Foam;

namespace ProjectTracker;

[Step]
public sealed partial record LoadTitle(int Id)
{
    private string Execute() => $"Project {Id}";
}

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => new LoadTitle(Id);
}
```

To call a wrapper as an extension, put it in a partial class such as `Operators`. A top-level wrapper has no chained factory. You can still create it directly with `new`.

# What not to do

Do not substitute a helper that returns `IStep<T>`. Foam still needs a declared plan call at that site. Put imperative work in a `[Step]` leaf and compose the leaf through its factory.

# Related

- [FOAM201: Unrecognized plan construct](./foam201.md): the expression has no supported plan form.
- [FOAM202: Ambiguous step call](./foam202.md): more than one visible factory actually matches, rather than being listed as a suggestion.
- [FOAM206: Unexpected operation binding](./foam206.md): C# selects a different operation from the one Foam checked.
- [FOAM212: Helper returning a step](./foam212.md): the call binds to a helper rather than a declared plan call.
- [Compose steps](../composition/then-do-map.md#do): call step factories in a composition.
