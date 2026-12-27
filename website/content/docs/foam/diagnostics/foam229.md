---
title: "FOAM229"
metaTitle: "FOAM229: Unsupported IfNull error - Foam"
description: "Unsupported IfNull error: what this Foam build error means and how to fix it."
---

**Unsupported IfNull error.** This is a build error.

# What you saw

```text wrap
'App.Job' cannot compose the IfNull error 'Missing'. The argument does not show a direct Foam error. Write '() => Error(error)', with the error for the missing value. See https://chillicream.com/docs/foam/diagnostics/foam229 or docs/diagnostics/foam229.md in the Foam package.
```

# Why it fires

In a composition, `IfNull` needs a parameterless expression lambda that calls Foam's `Error` directly. Foam uses that call to add the error to the contract and builds it only when the source succeeds with `null`.

# How to fix it

## The argument is a method group or stored delegate

Pass the lambda at the call site instead of passing a method or delegate by name.

```csharp
using Foam;
using static Foam.Flow;

namespace App;

public sealed record MissingName;

[Step]
public sealed partial record Job(string? Name)
{
    private static Failure Missing() => Error(new MissingName());

    private IStep<string> Execute() => Ok<string?>(Name).IfNull(Missing);
}
```

```csharp
using Foam;
using static Foam.Flow;

namespace App;

public sealed record MissingName;

[Step]
public sealed partial record Job(string? Name)
{
    private IStep<string> Execute() => Ok<string?>(Name).IfNull(() => Error(new MissingName()));
}
```

## The lambda has a block body

Write the `Error` call without braces or `return`. An anonymous `delegate { ... }` does not satisfy the requirement either.

```csharp
using Foam;
using static Foam.Flow;

namespace App;

public sealed record MissingName;

[Step]
public sealed partial record BlockJob(string? Name)
{
    private IStep<string> Execute() => Ok<string?>(Name).IfNull(() => { return Error(new MissingName()); });
}
```

```csharp
using Foam;
using static Foam.Flow;

namespace App;

public sealed record MissingName;

[Step]
public sealed partial record BlockJob(string? Name)
{
    private IStep<string> Execute() => Ok<string?>(Name).IfNull(() => Error(new MissingName()));
}
```

## The lambda calls a helper that returns `Failure`

Return the error value from the helper and call `Error` in the lambda.

```csharp
using Foam;
using static Foam.Flow;

namespace App;

public sealed record MissingName(string Field);

[Step]
public sealed partial record HelperJob(string? Name, string Field)
{
    private Failure MakeFailure() => Error(new MissingName(Field));

    private IStep<string> Execute() => Ok<string?>(Name).IfNull(() => MakeFailure());
}
```

```csharp
using Foam;
using static Foam.Flow;

namespace App;

public sealed record MissingName(string Field);

[Step]
public sealed partial record HelperJob(string? Name, string Field)
{
    private MissingName MakeError() => new(Field);

    private IStep<string> Execute() => Ok<string?>(Name).IfNull(() => Error(MakeError()));
}
```

## The lambda chooses between failures

`IfNull` covers one error type. If the error type can vary, use `Then` with a [`switch` expression](../composition/when-and-switch.md#return-an-error) to choose the error, and use `Ok` to pass on the non-null value.

When only the error data varies, put the conditional inside the argument to `Error`.

```csharp
using Foam;
using static Foam.Flow;

namespace App;

public sealed record MissingName(string Field);

[Step]
public sealed partial record ConditionalJob(string? Name, bool UseDisplayName)
{
    private IStep<string> Execute()
        => Ok<string?>(Name).IfNull(
            () => UseDisplayName ? Error(new MissingName("Display name")) : Error(new MissingName("Name")));
}
```

```csharp
using Foam;
using static Foam.Flow;

namespace App;

public sealed record MissingName(string Field);

[Step]
public sealed partial record ConditionalJob(string? Name, bool UseDisplayName)
{
    private IStep<string> Execute()
        => Ok<string?>(Name).IfNull(() => Error(new MissingName(UseDisplayName ? "Display name" : "Name")));
}
```
