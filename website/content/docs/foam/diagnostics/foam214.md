---
title: "FOAM214"
metaTitle: "FOAM214: Indirect step value - Foam"
description: "Indirect step value: what this Foam build error means and how to fix it."
---

**Indirect step value.** This is a build error.

# What you saw

```text wrap
'Projects.PreviewTitle' composes stored step value 'Cached'. 'Cached' is not a declared wrapper child. Replace the stored value with a direct step expression at this site. See https://chillicream.com/docs/foam/diagnostics/foam214 or docs/diagnostics/foam214.md in the Foam package.
```

If the message names `missing expression`, fix the C# syntax error first.

# Why it fires

Foam can build a plan from a direct step expression or run the child declared as a wrapper input. An indirect reference that Foam cannot lift as a call or trace to that child does not tell the generator which work to put in the plan or which step contracts to check.

# How to fix it

## A query selects a stored step

A `select` can run a step, but Foam must be able to include that step in the plan. If the query selects a property that holds a step Foam cannot resolve, use a direct step factory call instead. For example, write `select Titles.Read(project.Title)` instead of `select project.ReadTitleStep`.

## A wrapper call receives a stored step

The argument `Cached` names a field, not a direct step expression or a child declared on `PreviewTitle`. The same repair applies if the name refers to a property or appears in a positional wrapper constructor call.

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

public static partial class Titles
{
    [Step]
    public sealed partial record Read(string Title)
    {
        private Result<string> Execute() => Ok(Title);
    }
}

public static partial class Operators
{
    [Step]
    public sealed partial record KeepTitle(IStep<string> Child)
    {
        private IStep<string> Execute() => Child.Map(title => title);
    }
}

[Step]
public sealed partial record PreviewTitle
{
    private static readonly IStep<string> Cached = Titles.Read("Preview");

    private IStep<string> Execute() => Operators.KeepTitle(Cached);
}
```

Pass the factory call as the argument. Inside `Operators.KeepTitle`, `Child` remains a declared wrapper input.

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

public static partial class Titles
{
    [Step]
    public sealed partial record Read(string Title)
    {
        private Result<string> Execute() => Ok(Title);
    }
}

public static partial class Operators
{
    [Step]
    public sealed partial record KeepTitle(IStep<string> Child)
    {
        private IStep<string> Execute() => Child.Map(title => title);
    }
}

[Step]
public sealed partial record PreviewTitle
{
    private IStep<string> Execute() => Operators.KeepTitle(Titles.Read("Preview"));
}
```

## A branch returns a step captured by a pattern

The pattern binds `step` to a stored `IStep<string>`. Returning that variable does not declare the call for the first branch.

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

public static partial class Titles
{
    [Step]
    public sealed partial record Read(string Title)
    {
        private Result<string> Execute() => Ok(Title);
    }
}

[Step]
public sealed partial record PreviewTitle(string DefaultTitle)
{
    private static readonly IStep<string>? Cached = Titles.Read("Preview");

    private IStep<string> Execute() => Cached is { } step ? step : Titles.Read(DefaultTitle);
}
```

Store the title instead of the step. Select the title as data and pass it to the factory at the composition site.

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

public static partial class Titles
{
    [Step]
    public sealed partial record Read(string Title)
    {
        private Result<string> Execute() => Ok(Title);
    }
}

[Step]
public sealed partial record PreviewTitle(string DefaultTitle)
{
    private static readonly string? CachedTitle = "Preview";

    private IStep<string> Execute() => Titles.Read(CachedTitle ?? DefaultTitle);
}
```

## A query stores a private result in `let`

`let result = Find(id)` stores the whole `Result<T>`. Use `from value in Find(id)` to continue with the successful value or pass the error back to the caller.

# Related

- [FOAM201: Unrecognized plan construct](./foam201.md): Foam cannot lift the expression into a plan.
- [FOAM211: Statements before composition return](./foam211.md): the problem is an extra statement, such as a local declaration in `Execute`.
- [FOAM212: Helper returning a step](./foam212.md): a helper call hides the work instead of a stored value.
- [FOAM213: Dynamically built step](./foam213.md): runtime data determines the work to run.
- [Choose between a value and more work](../composition/then-do-map.md#map).
