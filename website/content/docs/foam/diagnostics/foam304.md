---
title: "FOAM304"
metaTitle: "FOAM304: Untyped error fallback - Foam"
description: "Untyped error fallback: what this Foam build warning means and how to fix it."
---

**Untyped error fallback.** This is a build warning. Your build still succeeds.

# What you saw

```text wrap
Fallback 'Titles.Default()' in 'Projects.PreviewTitle' handles every declared error. 'Titles.Read(StoredTitle, StoreAvailable)' can produce 'Projects.MissingTitle, Projects.TitleStoreUnavailable'. Select one intended error with a switch arm: 'Titles.Read(StoredTitle, StoreAvailable).OrElse(error => error switch { global::Projects.MissingTitle => Titles.Default(), _ => error })' or 'Titles.Read(StoredTitle, StoreAvailable).OrElse(error => error switch { global::Projects.TitleStoreUnavailable => Titles.Default(), _ => error })'. Do not recover unrelated errors by default. See https://chillicream.com/docs/foam/diagnostics/foam304 or docs/diagnostics/foam304.md in the Foam package.
```

# Why it fires

Passing a step directly to `OrElse` handles every failure from the source, so Foam cannot tell which errors you meant to recover from. FOAM304 names the known error types, or says `unknown` when Foam cannot name the errors. If the source cannot fail, Foam reports [FOAM309](./foam309.md) instead.

Inside a wrapper, Foam does not report FOAM304 for a handler that handles every error of the child. The wrapper does not know these errors, so there is none to pick. See [Handle the errors of the child](../wrapping-steps.md#handle-the-errors-of-the-child).

# How to fix it

## A fallback handles unrelated errors

Use these declarations with either composition:

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

public sealed record MissingTitle;
public sealed record TitleStoreUnavailable;

public static partial class Titles
{
    [Step]
    public sealed partial record Read(string? StoredTitle, bool StoreAvailable)
    {
        private Result<string> Execute()
            => !StoreAvailable ? Error(new TitleStoreUnavailable())
                : StoredTitle is { } title ? Ok(title) : Error(new MissingTitle());
    }
}

public static partial class Titles
{
    [Step]
    public sealed partial record Default
    {
        private Result<string> Execute() => Ok("Untitled");
    }
}
```

This composition returns `Untitled` both when the title is missing and when the store is unavailable:

```csharp
using Foam;

namespace Projects;

[Step]
public sealed partial record PreviewTitle(string? StoredTitle, bool StoreAvailable)
{
    private IStep<string> Execute() => Titles.Read(StoredTitle, StoreAvailable).OrElse(Titles.Default());
}
```

Each suggested alternative handles one error with a switch arm and passes other failures through unchanged.

Use a switch arm for `MissingTitle` so the preview still reports `TitleStoreUnavailable` to its caller:

```csharp
using Foam;

namespace Projects;

[Step]
public sealed partial record PreviewTitle(string? StoredTitle, bool StoreAvailable)
{
    private IStep<string> Execute()
        => Titles.Read(StoredTitle, StoreAvailable)
            .OrElse(error =>
                error switch
                {
                    MissingTitle => Titles.Default(),
                    _ => error
                }
            );
}
```

# What not to do

Do not add a handler for every type in the message. The suggestions are alternatives. Handling both errors would silence the warning but still turn a store outage into `Untitled`. Suppressing the warning also leaves that behavior in place.

# Related

- [Handle failures with OrElse and MapError](../errors/handling-errors.md#orelse).
