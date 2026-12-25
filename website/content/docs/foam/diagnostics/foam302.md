---
title: "FOAM302"
metaTitle: "FOAM302: Unknown error type - Foam"
description: "Unknown error type: what this Foam build error means and how to fix it."
---

**Unknown error type.** This is a build error.

# What you saw

```text wrap
'Error((object)new ProjectNotFound(Id))' in 'global::Projects.ReadProjectTitle' has no verified error type. The error type is 'object' and the contract expects 'none'. Use a concrete error type in 'Error((object)new ProjectNotFound(Id))'. Do not use 'object' as the error type. See https://chillicream.com/docs/foam/diagnostics/foam302 or docs/diagnostics/foam302.md in the Foam package.
```

# Why it fires

Foam needs a concrete error type it can name when a step fails, selects an error to handle, or translates one error into another. That type must stay the same after generation, or Foam cannot guarantee that the compiled code returns and handles the errors described by the step's contract.

# How to fix it

## A leaf returns a failure with an erased type

`Error` uses the type of its argument at compile time, not the type of the object at runtime. Here the cast makes `Error` use `object`, so the generated contract lists no errors (`none`).

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

public sealed record ProjectNotFound(int Id);

[Step]
public sealed partial record ReadProjectTitle(int Id)
{
    private Result<string> Execute() => Error((object)new ProjectNotFound(Id));
}
```

Pass the concrete value. You can name its type explicitly with `Error<ProjectNotFound>`.

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

public sealed record ProjectNotFound(int Id);

[Step]
public sealed partial record ReadProjectTitle(int Id)
{
    private Result<string> Execute() => Error<ProjectNotFound>(new ProjectNotFound(Id));
}
```

An unresolved, dynamic, anonymous, or open generic type also cannot serve as the error tag. Use a named error type with concrete type arguments. If the value comes from an external API as `object`, check its type or translate it into a Foam error you own before passing it to `Error`.

## A recovery returns a failure without a concrete type

The generator also checks `Error` inside a composition. Here the handler catches a known error, but the replacement failure has no type the plan can use.

```csharp
using Foam;
using static Foam.Flow;
using static Projects.Steps;

namespace Projects;

public sealed record ProjectNotFound(int Id);
public sealed record ProjectUnavailable(int Id);

[Step]
public sealed partial record ReadProjectTitle(int Id)
{
    private Result<string> Execute() => Error(new ProjectNotFound(Id));
}

[Step]
public sealed partial record TranslateProjectError(int Id)
{
    private IStep<string> Execute()
        => ReadProjectTitle(Id)
            .OrElse(error =>
                error switch
                {
                    ProjectNotFound missing => (Result<string>)Error((object)new ProjectUnavailable(missing.Id)),
                    _ => error
                }
            );
}
```

Keep the replacement type visible. To change only the error, use `MapError` and return the `ProjectUnavailable` value directly. An `object` arm would use the value's run-time type and leave the contract open instead.

```csharp
using Foam;
using static Foam.Flow;
using static Projects.Steps;

namespace Projects;

public sealed record ProjectNotFound(int Id);
public sealed record ProjectUnavailable(int Id);

[Step]
public sealed partial record ReadProjectTitle(int Id)
{
    private Result<string> Execute() => Error(new ProjectNotFound(Id));
}

[Step]
public sealed partial record TranslateProjectError(int Id)
{
    private IStep<string> Execute()
        => ReadProjectTitle(Id)
            .MapError(error =>
                error switch
                {
                    ProjectNotFound missing => new ProjectUnavailable(missing.Id),
                    _ => error
                }
            );
}
```

Use an unambiguous error type name in a pattern or result. For example, write `global::Projects.Error` if the composition's generated nested `Error` would hide your error type. Foam then also reports [FOAM107](./foam107.md#the-step-uses-your-own-type-named-error) at the name.

## An overload changes the error type after generation

When the generator gives `ReadProjectTitle` its step interface, C# can choose the `Translate(IStep<string>)` overload instead of `Translate(object)`. In a composition, Foam checks the error at each site, even if the overall set of errors has not changed. When this changes the inferred error type of an `Error`, Foam reports FOAM302 at the `Error` call.

```csharp
using Foam;
using static Foam.Flow;
using static Projects.Steps;

namespace Projects;

public sealed record ProjectNotFound;
public sealed record ProjectUnavailable;

[Step]
public sealed partial record ReadProjectTitle
{
    private Result<string> Execute() => Error(new ProjectNotFound());
}

[Step]
public sealed partial record TranslateProjectError
{
    private static ProjectNotFound Translate(object step) => new();
    private static ProjectUnavailable Translate(IStep<string> step) => new();

    private IStep<string> Execute()
        => ReadProjectTitle()
            .OrElse(error =>
                error switch
                {
                    ProjectNotFound => (Result<string>)Error(Translate(new ReadProjectTitle())),
                    _ => error
                }
            );
}
```

Select a stable overload or use a helper with a distinct name. Use `MapError` to replace the error. Here the cast selects the same overload before and after generation. It applies to the helper input, not to the returned error.

```csharp
using Foam;
using static Foam.Flow;
using static Projects.Steps;

namespace Projects;

public sealed record ProjectNotFound;
public sealed record ProjectUnavailable;

[Step]
public sealed partial record ReadProjectTitle
{
    private Result<string> Execute() => Error(new ProjectNotFound());
}

[Step]
public sealed partial record TranslateProjectError
{
    private static ProjectNotFound Translate(object step) => new();
    private static ProjectUnavailable Translate(IStep<string> step) => new();

    private IStep<string> Execute()
        => ReadProjectTitle()
            .MapError(error =>
                error switch
                {
                    ProjectNotFound => Translate((object)new ReadProjectTitle()),
                    _ => error
                }
            );
}
```

## A leaf's final failures differ from its declared errors

Overload selection can also change a leaf's errors. In that case, Foam compares the final set of failure types with the generated contract and reports on `Execute`. Look for the failure that introduced or removed a type in the reported sets.

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

public sealed record ProjectNotFound;
public sealed record ProjectUnavailable;

[Step]
public sealed partial record ReadProjectTitle
{
    private Result<string> Execute() => Error(new ProjectNotFound());
}

[Step]
public sealed partial record TranslateProjectError
{
    private static ProjectNotFound Translate(object step) => new();
    private static ProjectUnavailable Translate(IStep<string> step) => new();

    private Result<string> Execute() => Error(Translate(new ReadProjectTitle()));
}
```

Make the failure type and the helper call agree. `Error<ProjectNotFound>` alone would not fix the helper call if it still returned `ProjectUnavailable`.

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

public sealed record ProjectNotFound;
public sealed record ProjectUnavailable;

[Step]
public sealed partial record ReadProjectTitle
{
    private Result<string> Execute() => Error(new ProjectNotFound());
}

[Step]
public sealed partial record TranslateProjectError
{
    private static ProjectNotFound Translate(object step) => new();
    private static ProjectUnavailable Translate(IStep<string> step) => new();

    private Result<string> Execute() => Error<ProjectNotFound>(Translate((object)new ReadProjectTitle()));
}
```

# What not to do

Do not use `Error<object>` to make different payload types fit one branch. The error tag is still `object`, even if every payload at runtime is a `ProjectNotFound`. Use a typed switch pattern to handle a specific payload; `_ => error` preserves every other failure.

# Related

- [FOAM301: Unclear leaf outcome](./foam301.md): Foam cannot tell whether a leaf return is a success or a failure.
- [FOAM304: Untyped error fallback](./foam304.md): a fallback handles every declared error from its source.
- [Handle failures with OrElse and MapError](../errors/handling-errors.md#orelse).
