---
title: "FOAM507"
metaTitle: "FOAM507: Recovery inside open wrapper contract - Foam"
description: "Recovery inside open wrapper contract: what this Foam build error means and how to fix it."
---

**Recovery inside open wrapper contract.** This is a build error.

# What you saw

```text wrap
Recovery 'MapError' in 'Wrap' handles errors from child 'Child'. The child's error set is open inside the wrapper. Handle every error, or name error types without a condition and end with '_ => error'. Otherwise handle the error after calling 'Wrap', where the child's errors are known. See https://chillicream.com/docs/foam/diagnostics/foam507 or docs/diagnostics/foam507.md in the Foam package.
```

# Why it fires

A wrapper's `IStep<T>` input tells Foam the child's success type, but not which errors the caller's child can return. Foam still has to tell every caller which errors are left after the wrapper. It can do so for two forms of a handler:

- **It handles every error**, such as `_ => Ok(0)`. No error of the child is left.
- **It names error types and passes on the rest.** Every arm but the last one names types without a condition, and the last arm is `_ => error`.

With any other handler, the errors that are left depend on values or on errors that the wrapper does not know. This is the case for an arm with a `when` clause or a property pattern, and for a switch that passes on a named error and handles the rest.

# How to fix it

## Translate a child error with `MapError`

This wrapper passes on `Missing` and replaces every other error. Only the caller knows whether there are others.

```csharp
using Foam;

public sealed record Missing;
public sealed record Unavailable;

public static partial class Operators
{
    [Step]
    public sealed partial record Wrap(IStep<int> Child)
    {
        private IStep<int> Execute()
            => Child.MapError(error =>
                error switch
                {
                    Missing => error,
                    _ => new Unavailable()
                }
            );
    }
}
```

Name the error that the wrapper replaces, and pass on the rest.

```csharp
using Foam;

public sealed record Busy;
public sealed record Unavailable;

public static partial class Operators
{
    [Step]
    public sealed partial record Wrap(IStep<int> Child)
    {
        private IStep<int> Execute()
            => Child.MapError(error =>
                error switch
                {
                    Busy => new Unavailable(),
                    _ => error
                }
            );
    }
}
```

If you cannot name the errors, let the wrapper pass them all through, and translate them after calling `Operators.Wrap` with a child that declares them.

```csharp
using Foam;
using static Foam.Flow;

public sealed record Missing;
public sealed record Unavailable;

[Step]
public sealed partial record Read(int? Value)
{
    private Result<int> Execute() => Value is { } value ? Ok(value) : Error(new Missing());
}

public static partial class Operators
{
    [Step]
    public sealed partial record Wrap(IStep<int> Child)
    {
        private IStep<int> Execute() => Child;
    }
}

[Step]
public sealed partial record ReadWrapped(int? Value)
{
    private IStep<int> Execute()
        => Operators.Wrap(new Read(Value))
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

The same rule applies to `OrElse`. Here, a property of the error decides whether the wrapper handles it, so `Missing` can still leave the wrapper.

```csharp
using Foam;
using static Foam.Flow;

public sealed record Missing(bool IsOptional);

public static partial class Operators
{
    [Step]
    public sealed partial record Wrap(IStep<int> Child)
    {
        private IStep<int> Execute()
            => Child.OrElse(error =>
                error switch
                {
                    Missing { IsOptional: true } => Ok(0),
                    _ => error
                }
            );
    }
}
```

Handle the type without a condition, or give the optional case an error type of its own.

```csharp
using Foam;
using static Foam.Flow;

public sealed record OptionalMissing;

public static partial class Operators
{
    [Step]
    public sealed partial record Wrap(IStep<int> Child)
    {
        private IStep<int> Execute()
            => Child.OrElse(error =>
                error switch
                {
                    OptionalMissing => Ok(0),
                    _ => error
                }
            );
    }
}
```

If the condition is needed, move the handler to the caller, after `Operators.Wrap`.

```csharp
using Foam;
using static Foam.Flow;

public sealed record Missing(bool IsOptional);

[Step]
public sealed partial record Read(int? Value, bool IsOptional)
{
    private Result<int> Execute() => Value is { } value ? Ok(value) : Error(new Missing(IsOptional));
}

public static partial class Operators
{
    [Step]
    public sealed partial record Wrap(IStep<int> Child)
    {
        private IStep<int> Execute() => Child;
    }
}

[Step]
public sealed partial record ReadWrapped(int? Value, bool IsOptional)
{
    private IStep<int> Execute()
        => Operators.Wrap(new Read(Value, IsOptional))
            .OrElse(error =>
                error switch
                {
                    Missing { IsOptional: true } => Ok(0),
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

public sealed record Missing;

[Step]
public sealed partial record Read(int? Value)
{
    private Result<int> Execute() => Value is { } value ? Ok(value) : Error(new Missing());
}

public static partial class Operators
{
    [Step]
    public sealed partial record Wrap(IStep<int> Child)
    {
        private IStep<int> Execute() => Validate(Child, new Read(1)).Map((first, second) => first + second);
    }
}
```

Let `Operators.Wrap` run the child outside `Validate`. Collect the errors at the call site, where the child's errors are known.

```csharp
using Foam;
using static Foam.Flow;

public sealed record Missing;

[Step]
public sealed partial record Read(int? Value)
{
    private Result<int> Execute() => Value is { } value ? Ok(value) : Error(new Missing());
}

public static partial class Operators
{
    [Step]
    public sealed partial record Wrap(IStep<int> Child)
    {
        private IStep<int> Execute() => Child;
    }
}

[Step]
public sealed partial record ReadBoth(int? Value)
{
    private IStep<int> Execute()
        => Validate(Operators.Wrap(new Read(Value)), new Read(1)).Map((first, second) => first + second);
}
```

# What not to do

Do not handle every error only to silence FOAM507. The caller then cannot tell a missing value from a store that is offline. Do so when hiding the reason is the purpose of the wrapper, such as in [`OrNull`](../wrapping-steps.md#handle-the-errors-of-the-child).

# Related

- [FOAM104: Non-positional step input storage](./foam104.md): keep the wrapper's positional input as declared.
- [FOAM505: Invalid wrapper signature](./foam505.md): declare one supported child input.
- [FOAM506: Incorrect wrapper child execution](./foam506.md): run the child exactly once on each successful path.
- [Wrap one step in another](../wrapping-steps.md).
- [Handle failures with OrElse and MapError](../errors/handling-errors.md#orelse).
