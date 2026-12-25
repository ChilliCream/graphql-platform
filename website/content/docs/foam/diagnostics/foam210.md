---
title: "FOAM210"
metaTitle: "FOAM210: Unknown step - Foam"
description: "Unknown step: what this Foam build error means and how to fix it."
---

**Unknown step.** This is a build error.

# What you saw

```text wrap
No step named 'LoadTtile'. Did you mean 'LoadTitle(int)'? See https://chillicream.com/docs/foam/diagnostics/foam210 or docs/diagnostics/foam210.md in the Foam package.
```

Foam may suggest a spelling, show how to import or qualify a factory, or list candidates without picking one. It can also report the full call without a suggestion:

```text wrap
'Lookup.LoadTitle(Id)' in 'ShowTitle' does not name a known step. No visible Foam factory matches 'Lookup.LoadTitle'. Call the intended '[Step]' record through its namespace's 'Steps' factory. Do not substitute an arbitrary helper that returns 'IStep<T>'. See https://chillicream.com/docs/foam/diagnostics/foam210 or docs/diagnostics/foam210.md in the Foam package.
```

# Why it fires

Foam cannot match a call in a composition to a visible step factory. Without a match, it cannot build that part of the plan or check the called step's inputs and errors.

# How to fix it

Keep this `Projects` declaration in a separate source file for the title examples. Compile each version of `ShowTitle` separately.

```csharp
using Foam;

namespace Projects;

[Step]
public sealed partial record LoadTitle(int Id)
{
    private Result<string> Execute() => Flow.Ok($"Project {Id}");
}
```

## The factory name is misspelled

The static import is correct, but the call says `LoadTtile`.

```csharp
using Foam;
using static Projects.Steps;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => LoadTtile(Id);
}
```

Use the name and casing from the factory signature.

```csharp
using Foam;
using static Projects.Steps;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => LoadTitle(Id);
}
```

## The factory is not imported

A bare call to `LoadTitle` cannot see `Projects.Steps` without a static import.

```csharp
using Foam;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => LoadTitle(Id);
}
```

Qualify the call as `Projects.Steps.LoadTitle(Id)`, or add `using static Projects.Steps;` if you want to keep the bare call.

```csharp
using Foam;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => Projects.Steps.LoadTitle(Id);
}
```

## The call names the wrong `Steps` class

This `Steps` refers to `App.Steps`, which has a factory for `ShowTitle`, not `LoadTitle`.

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => Steps.LoadTitle(Id);
}
```

Name the namespace that declares the step.

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => Projects.Steps.LoadTitle(Id);
}
```

## Several suggestions are possible

For this example, add a second `LoadTitle` leaf in a separate file alongside the `Projects` leaf.

```csharp
using Foam;

namespace Archive;

[Step]
public sealed partial record LoadTitle(int Id)
{
    private Result<string> Execute() => Flow.Ok($"Archived project {Id}");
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

Qualify the call with the namespace you intend to use. This version reads the archive title.

```csharp
using Foam;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => Archive.Steps.LoadTitle(Id);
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
    private IStep<string> Execute() => FormatInvoiceLabel(Number);
}
```

Declare the missing work as a `[Step]` leaf and call its generated factory.

```csharp
using Foam;
using static Billing.Steps;

namespace Billing;

[Step]
public sealed partial record FormatInvoiceLabel(int Number)
{
    private Result<string> Execute() => Flow.Ok($"Invoice #{Number}");
}

[Step]
public sealed partial record ShowInvoice(int Number)
{
    private IStep<string> Execute() => FormatInvoiceLabel(Number);
}
```

## A type alias hides the factory from Foam

Use the `Projects` declaration again. Foam can report the whole call with “No visible Foam factory matches” when it cannot resolve the type alias as a plan call.

```csharp
using Foam;
using Lookup = Projects.Steps;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => Lookup.LoadTitle(Id);
}
```

Call the factory through its namespace instead.

```csharp
using Foam;

[Step]
public sealed partial record ShowTitle(int Id)
{
    private IStep<string> Execute() => Projects.Steps.LoadTitle(Id);
}
```

# What not to do

Do not substitute a helper that returns `IStep<T>`. Foam still needs a declared plan call at that site. Put imperative work in a `[Step]` leaf and compose the leaf through its factory.

# Related

- [FOAM201: Unrecognized plan construct](./foam201.md): the expression has no supported plan form.
- [FOAM202: Ambiguous step call](./foam202.md): more than one visible factory actually matches, rather than being listed as a suggestion.
- [FOAM206: Unexpected operation binding](./foam206.md): C# selects a different operation from the one Foam checked.
- [FOAM212: Helper returning a step](./foam212.md): the call binds to a helper rather than a declared plan call.
- [Compose steps](../composition/then-do-map.md#do): call step factories in a composition.
