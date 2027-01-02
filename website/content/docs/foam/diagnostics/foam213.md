---
title: "FOAM213"
metaTitle: "FOAM213: Dynamically built step - Foam"
description: "Dynamically built step: what this Foam build error means and how to fix it."
---

**Dynamically built step.** This is a build error.

# What you saw

```text wrap
'Projects.TotalProjectIds' builds steps dynamically in 'Builder.Build(Ids)'. 'Builder.Build(Ids)' determines the work at runtime. Run the data-dependent work inside a leaf returning 'Result<global::System.Int32>'. Compose that leaf at this site. Do not move dynamic plan construction into an 'IStep<T>' helper. See https://chillicream.com/docs/foam/diagnostics/foam213 or docs/diagnostics/foam213.md in the Foam package.
```

# Why it fires

This error marks a C# `dynamic` expression where Foam expects a step in a composition. Foam builds the plan at compile time, so it cannot tell which steps the expression will produce or check their contracts. Runtime data can still supply arguments to known calls or choose between branches that the composition declares explicitly.

# How to fix it

## A call builds a batch of steps at runtime

`Builder.Build(Ids)` uses dynamic dispatch. In this example, the builder creates one step per ID and combines the steps to add the IDs, so the number of steps depends on the input.

```csharp
using Foam;

namespace Projects;

[Step]
public sealed partial record TotalProjectIds(dynamic Builder, int[] Ids)
{
    private IStep<int> Execute() => Builder.Build(Ids);
}
```

Pass the IDs to one declared leaf. The leaf adds them and returns the total instead of building a chain of steps.

```csharp
using System.Linq;
using Foam;

namespace Projects;

[Step]
public sealed partial record SumIds(int[] Ids)
{
    private Result<int> Execute() => Flow.Ok(Ids.Sum());
}

[Step]
public sealed partial record TotalProjectIds(int[] Ids)
{
    private IStep<int> Execute() => new SumIds(Ids);
}
```

## A dynamic input supplies the step to run

`Work` is already a step supplied by the caller, but the composition sees only its `dynamic` type. A dynamic member or index access in place of `Work` has the same problem.

```csharp
using Foam;

namespace Projects;

[Step]
public sealed partial record PreviewTitle(dynamic Work)
{
    private IStep<string> Execute() => Work;
}
```

If the caller supplies either a plain-title step or an uppercase-title step, pass the title and the casing option instead. The declared leaf chooses the casing and returns the title.

```csharp
using Foam;

namespace Projects;

[Step]
public sealed partial record FormatTitle(string Title, bool Uppercase)
{
    private Result<string> Execute() => Flow.Ok(Uppercase ? Title.ToUpperInvariant() : Title);
}

[Step]
public sealed partial record PreviewTitle(string Title, bool Uppercase)
{
    private IStep<string> Execute() => new FormatTitle(Title, Uppercase);
}
```

## A loop passes a `dynamic` value to a step

The input `Value` of `Settings.Format` is `object`, but `item.Value` is `dynamic`. C# reports CS1973 because it cannot dispatch the group's extension method dynamically. Foam also reports FOAM213 because it cannot determine the step at compile time.

```csharp
using System.Collections.Generic;
using Foam;
using static Foam.Flow;

namespace Projects;

public sealed record Setting(string Name, dynamic Value);

public static partial class Settings
{
    [Step]
    public sealed partial record Get(int ProjectId)
    {
        private List<Setting> Execute() => [new("Limit", ProjectId), new("Title", "Board")];
    }
}

public static partial class Settings
{
    [Step]
    public sealed partial record Format(string Name, object Value)
    {
        private string Execute() => $"{Name}: {Value}";
    }
}

[Step]
public sealed partial record ListSettings(int ProjectId)
{
    private IStep<string> Execute()
        => Settings.Get(ProjectId)
            .Then(settings => ForEach(settings, item => Settings.Format(item.Name, item.Value)))
            .Map(lines => string.Join(", ", lines));
}
```

Cast `item.Value` to `object`, the declared input type, to fix both errors:

```csharp
using System.Collections.Generic;
using Foam;
using static Foam.Flow;

namespace Projects;

public sealed record Setting(string Name, dynamic Value);

public static partial class Settings
{
    [Step]
    public sealed partial record Get(int ProjectId)
    {
        private List<Setting> Execute() => [new("Limit", ProjectId), new("Title", "Board")];
    }
}

public static partial class Settings
{
    [Step]
    public sealed partial record Format(string Name, object Value)
    {
        private string Execute() => $"{Name}: {Value}";
    }
}

[Step]
public sealed partial record ListSettings(int ProjectId)
{
    private IStep<string> Execute()
        => Settings.Get(ProjectId)
            .Then(settings => ForEach(settings, item => Settings.Format(item.Name, (object)item.Value)))
            .Map(lines => string.Join(", ", lines));
}
```

# What not to do

Do not hide the construction in a helper that returns `IStep<T>`. The helper still returns work that Foam cannot put in the plan. Casting a `dynamic` step expression to `IStep<T>` does not help either: Foam still sees the dynamic expression inside the cast.

# Related

- [FOAM201: Unrecognized plan construct](./foam201.md): Foam cannot lift the expression into a plan.
- [FOAM212: Helper returning a step](./foam212.md): a helper returns work instead of declaring it at the call site.
- [FOAM214: Indirect step value](./foam214.md): Foam cannot lift a stored step value or trace it to a declared wrapper child.
