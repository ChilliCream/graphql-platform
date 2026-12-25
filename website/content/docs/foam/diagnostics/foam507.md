---
title: "FOAM507"
metaTitle: "FOAM507: Recovery inside open wrapper contract - Foam"
description: "Recovery inside open wrapper contract: what this Foam build error means and how to fix it."
---

**Recovery inside open wrapper contract.** This is a build error.

# What you saw

```text wrap
Recovery 'MapError' in 'Wrap' handles errors from child 'Child'. The child's error set is open inside the wrapper. Handle the error after calling 'Wrap', where the child's errors are known. See https://chillicream.com/docs/foam/diagnostics/foam507 or docs/diagnostics/foam507.md in the Foam package.
```

# Why it fires

A wrapper's `IStep<T>` input tells Foam the child's success type, but not which errors the caller's child can return. Foam does not allow a handler on the child inside the wrapper, even with a final `_ => error`. Move the handler to the wrapper call site. If the child at that site still has unknown errors, include a catch-all arm ([FOAM310](./foam310.md)).

# How to fix it

## Translate a child error with `MapError`

This wrapper tries to translate `Missing` before it knows whether the child can return it.

```csharp
using Foam;

public sealed record Missing;
public sealed record Unavailable;

[Step]
public sealed partial record Wrap(IStep<int> Child)
{
    private IStep<int> Execute()
        => Child.MapError(error =>
            error switch
            {
                Missing => new Unavailable(),
                _ => error
            }
        );
}
```

Let `Wrap` pass the child's errors through. Translate `Missing` after calling `Wrap` with a child that declares it.

```csharp
using Foam;
using static Foam.Flow;
using static Steps;

public sealed record Missing;
public sealed record Unavailable;

[Step]
public sealed partial record Read(int? Value)
{
    private Result<int> Execute() => Value is { } value ? Ok(value) : Error(new Missing());
}

[Step]
public sealed partial record Wrap(IStep<int> Child)
{
    private IStep<int> Execute() => Child;
}

[Step]
public sealed partial record ReadWrapped(int? Value)
{
    private IStep<int> Execute()
        => Wrap(Read(Value))
            .MapError(error =>
                error switch
                {
                    Missing => new Unavailable(),
                    _ => error
                }
            );
}
```

## Handle a child error with `OrElse`

The same restriction applies to `OrElse`.

```csharp
using Foam;
using static Foam.Flow;

public sealed record Missing;
public sealed record Unavailable;

[Step]
public sealed partial record Wrap(IStep<int> Child)
{
    private IStep<int> Execute()
        => Child.OrElse(error =>
            error switch
            {
                Missing => Ok(0),
                _ => error
            }
        );
}
```

Move the handler to the caller, after `Wrap`.

```csharp
using Foam;
using static Foam.Flow;
using static Steps;

public sealed record Missing;
public sealed record Unavailable;

[Step]
public sealed partial record Read(int? Value)
{
    private Result<int> Execute() => Value is { } value ? Ok(value) : Error(new Missing());
}

[Step]
public sealed partial record Wrap(IStep<int> Child)
{
    private IStep<int> Execute() => Child;
}

[Step]
public sealed partial record ReadWrapped(int? Value)
{
    private IStep<int> Execute()
        => Wrap(Read(Value))
            .OrElse(error =>
                error switch
                {
                    Missing => Ok(0),
                    _ => error
                }
            );
}
```

## Collect a child error with `Validate`

`Validate` collects the errors of its steps into one `ValidationFailed`, so it cannot collect from a child whose errors are open. Foam reports the `Validate` call:

```text wrap
'Validate' in 'Wrap' collects errors from child 'Child'. The child's error set is open inside the wrapper. Handle the error after calling 'Wrap', where the child's errors are known. See https://chillicream.com/docs/foam/diagnostics/foam507 or docs/diagnostics/foam507.md in the Foam package.
```

```csharp
using Foam;
using static Foam.Flow;
using static Steps;

public sealed record Missing;

[Step]
public sealed partial record Read(int? Value)
{
    private Result<int> Execute() => Value is { } value ? Ok(value) : Error(new Missing());
}

[Step]
public sealed partial record Wrap(IStep<int> Child)
{
    private IStep<int> Execute() => Validate(Child, Read(1)).Map((first, second) => first + second);
}
```

Let `Wrap` run the child outside `Validate`. Collect the errors at the call site, where the child's errors are known.

```csharp
using Foam;
using static Foam.Flow;
using static Steps;

public sealed record Missing;

[Step]
public sealed partial record Read(int? Value)
{
    private Result<int> Execute() => Value is { } value ? Ok(value) : Error(new Missing());
}

[Step]
public sealed partial record Wrap(IStep<int> Child)
{
    private IStep<int> Execute() => Child;
}

[Step]
public sealed partial record ReadBoth(int? Value)
{
    private IStep<int> Execute()
        => Validate(Wrap(Read(Value)), Read(1)).Map((first, second) => first + second);
}
```

## Recovery to success or an untyped fallback

Turning a child failure into success inside the wrapper is not a way around FOAM507. A bare fallback is also invalid there. At the caller, prefer a switch over the error payload to a fallback that handles every failure ([FOAM304](./foam304.md)).

# Related

- [FOAM104: Non-positional step input storage](./foam104.md): keep the wrapper's positional input as declared.
- [FOAM505: Invalid wrapper signature](./foam505.md): declare one supported child input.
- [FOAM506: Incorrect wrapper child execution](./foam506.md): run the child exactly once on each successful path.
- [Wrap one step in another](../wrapping-steps.md).
- [Handle failures with OrElse and MapError](../errors/handling-errors.md#orelse).
