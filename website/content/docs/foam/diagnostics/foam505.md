---
title: "FOAM505"
metaTitle: "FOAM505: Invalid wrapper signature - Foam"
description: "Invalid wrapper signature: what this Foam build error means and how to fix it."
---

**Invalid wrapper signature.** This is a build error.

# What you saw

```text wrap
'TrimTitle' has an invalid wrapper signature. Found 'System.Threading.Tasks.ValueTask<Foam.Result<string>> Execute(Foam.StepContext context)' with child inputs 'Foam.IStep<System.String> Next'. Declare one 'IStep<T>' child and parameterless 'IStep<T> Execute()': 'partial record TrimTitle(IStep<string> Next) { private IStep<string> Execute() => Next; }'. See https://chillicream.com/docs/foam/diagnostics/foam505 or docs/diagnostics/foam505.md in the Foam package.
```

# Why it fires

A `[Step]` wrapper declares exactly one positional `IStep<T>` child and returns a plan from a parameterless `Execute()`. A generic wrapper has at most two type parameters and uses the first as both the child value and the result type. The first can have the constraint `class`, and then the result type can also be `T?`. No other constraint is supported. Without a supported declaration, Foam cannot connect the caller's child to the wrapper plan and carry the child's contract through to the caller.

A generic leaf does not need a child. It has at most two type parameters, and both can have constraints. A leaf that cannot fail can return any value or nothing. A leaf that can fail returns `Result<X>`, where neither `X` nor any of its error types depends on a type parameter. A generic leaf cannot be a Mocha message.

# How to fix it

## `Execute()` runs the child like a leaf

This declares a child but returns the result of running it instead of a plan:

```csharp
using System.Threading.Tasks;
using Foam;

public static partial class Operators
{
    [Step]
    public sealed partial record TrimTitle(IStep<string> Next)
    {
        private ValueTask<Result<string>> Execute(StepContext context) => context.InvokeAsync(Next);
    }
}
```

Return `Next` directly to forward it, or compose it with a fluent operation. Here `Map` trims the value on success and leaves failures alone.

```csharp
using Foam;

public static partial class Operators
{
    [Step]
    public sealed partial record TrimTitle(IStep<string> Next)
    {
        private IStep<string> Execute() => Next.Map(title => title.Trim());
    }
}
```

The same rule applies to leaves returning `Result<T>` or `Task<Result<T>>`. A method that returns `IStep<T>` but takes execution parameters has a separate signature error, FOAM103.

## The wrapper declares two children

`Next` and `Suffix` both count as child steps:

```csharp
using Foam;

[Step]
public sealed partial record AppendTitleSuffix(IStep<string> Next, IStep<string> Suffix)
{
    private IStep<string> Execute() => Next.Then(title => Suffix.Map(suffix => title + suffix));
}
```

If the suffix is already known, pass it as data. If both inputs are work, compose them into one named child at the call site and pass that child to the wrapper.

```csharp
using Foam;

[Step]
public sealed partial record AppendTitleSuffix(IStep<string> Next, string Suffix)
{
    private IStep<string> Execute() => Next.Map(title => title + Suffix);
}
```

## A generic leaf returns `Result<T>`

The value type of this leaf is its type parameter:

```csharp
using Foam;

[Step]
public sealed partial record Echo<T>(T Value)
{
    private Result<T> Execute() => Flow.Ok(Value);
}
```

The message for a generic leaf names the type that depends on the type parameter:

```text wrap
The generic leaf 'Echo' has an unsupported signature. Found 'Foam.Result<T> Execute()'. Its value type 'T' depends on a type parameter. In a generic leaf that can fail, use a value type and error types without type parameters, such as 'Result<Unit>'. A generic leaf that cannot fail can return any value. See https://chillicream.com/docs/foam/diagnostics/foam505 or docs/diagnostics/foam505.md in the Foam package.
```

This leaf cannot fail, so return the value itself:

```csharp
using Foam;

[Step]
public sealed partial record Echo<T>(T Value)
{
    private T Execute() => Value;
}
```

A generic composition always needs a child. Use a concrete type if it has none. If the caller should supply work instead of data, declare an `IStep<T>` child and compose it from a parameterless `Execute()`.

## An error type of a generic leaf depends on a type parameter

The value type `Unit` is supported here, but the error type `DeniedFor<T>` is not:

```csharp
using Foam;

public sealed record DeniedFor<T>(T Resource);

[Step]
public sealed partial record CheckOwner<T>(T Resource, bool IsOwner)
{
    private Result<Unit> Execute()
        => IsOwner ? Flow.Ok() : Flow.Error(new DeniedFor<T>(Resource));
}
```

```text wrap
The generic leaf 'CheckOwner' has an unsupported signature. Found 'Foam.Result<Foam.Unit> Execute()'. Its error type 'DeniedFor<T>' depends on a type parameter. In a generic leaf that can fail, use a value type and error types without type parameters, such as 'Result<Unit>'. A generic leaf that cannot fail can return any value. See https://chillicream.com/docs/foam/diagnostics/foam505 or docs/diagnostics/foam505.md in the Foam package.
```

Use an error type without type parameters. It can carry what the caller needs to know as data:

```csharp
using Foam;

public sealed record Denied(string ResourceType);

[Step]
public sealed partial record CheckOwner<T>(T Resource, bool IsOwner)
{
    private Result<Unit> Execute()
        => IsOwner ? Flow.Ok() : Flow.Error(new Denied(typeof(T).Name));
}
```

## The generic child has the wrong value type

A concrete child type does not match the first type parameter, even when `Execute()` returns `IStep<T>`:

```csharp
using Foam;

[Step]
public sealed partial record ReplaceValue<T>(IStep<string> Next, T Replacement)
{
    private IStep<T> Execute() => Next.Map(_ => Replacement);
}
```

Take `IStep<T>` as the child if this operation is meant to replace the value with another value of the same type.

```csharp
using Foam;

[Step]
public sealed partial record ReplaceValue<T>(IStep<T> Next, T Replacement)
{
    private IStep<T> Execute() => Next.Map(_ => Replacement);
}
```

## The generic wrapper returns a different value type

This generic wrapper takes an `IStep<T>` but returns an `IStep<int>`:

```csharp
using System;
using Foam;

[Step]
public sealed partial record MeasureTitle<T>(IStep<T> Next, Func<T, int> Measure)
{
    private IStep<int> Execute() => Next.Map(title => Measure(title));
}
```

If the wrapper needs to stay generic, return `IStep<T>` and apply the conversion with `Map` after the wrapper call. If the child type is known, a non-generic wrapper can change the result type:

```csharp
using System;
using Foam;

[Step]
public sealed partial record MeasureTitle(IStep<string> Next, Func<string, int> Measure)
{
    private IStep<int> Execute() => Next.Map(title => Measure(title));
}
```

## The wrapper has too many type parameters

The first type parameter is for the child and result. The second is optional. A third is not supported:

```csharp
using Foam;

[Step]
public sealed partial record Forward<T, TLabel, TCategory>(IStep<T> Next, TLabel Label, TCategory Category)
{
    private IStep<T> Execute() => Next;
}
```

Keep the child type and use a concrete type for one of the extra inputs.

```csharp
using Foam;

[Step]
public sealed partial record Forward<T, TLabel>(IStep<T> Next, TLabel Label, string Category)
{
    private IStep<T> Execute() => Next;
}
```

## A generic type parameter has a constraint

For a generic wrapper, Foam supports only `class` on the first type parameter. A generic leaf may constrain both type parameters. This wrapper uses `notnull`:

```csharp
using Foam;

[Step]
public sealed partial record Forward<T, TLabel>(IStep<T> Next, TLabel Label)
    where T : notnull
    where TLabel : notnull
{
    private IStep<T> Execute() => Next;
}
```

Remove the constraints if the wrapper does not need them. If it needs a particular type, use that concrete type rather than a constrained type parameter.

```csharp
using Foam;

[Step]
public sealed partial record Forward<T, TLabel>(IStep<T> Next, TLabel Label)
{
    private IStep<T> Execute() => Next;
}
```

## The wrapper returns `T?` without a constraint

For a value type such as `int`, an unconstrained `T?` is still `int`. The wrapper would return `0` instead of `null`:

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record OrNull<T>(IStep<T> Next)
{
    private IStep<T?> Execute() => Next.Map(value => (T?)value).OrElse(_ => Ok<T?>(default));
}
```

Add `where T : class`. A child that returns a value type then gets [FOAM204](./foam204.md#the-wrapper-takes-only-reference-types) at the call.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record OrNull<T>(IStep<T> Next) where T : class
{
    private IStep<T?> Execute() => Next.Map(value => (T?)value).OrElse(_ => Ok<T?>(null));
}
```

## The wrapper is also a Mocha message

A Mocha entry point cannot take a child step as a message input. These examples require `Mocha.Mediator` as well as Foam.

```csharp
using Foam;

namespace Projects;

[Step]
public sealed partial record ReadTitle(IStep<string> Next) : Mocha.Mediator.IQuery<string>
{
    private IStep<string> Execute() => Next;
}
```

Give the message ordinary data inputs. Compose the child inside the message step and call a separate wrapper that does not declare the message interface.

```csharp
using Foam;

namespace Projects;

public static partial class Titles
{
    [Step]
    public sealed partial record Echo(string Title)
    {
        private Result<string> Execute() => Flow.Ok(Title);
    }
}

public static partial class Operators
{
    [Step]
    public sealed partial record TrimTitle(IStep<string> Next)
    {
        private IStep<string> Execute() => Next.Map(title => title.Trim());
    }
}

[Step]
public sealed partial record ReadTitle(string Title) : Mocha.Mediator.IQuery<string>
{
    private IStep<string> Execute() => Titles.Echo(Title).TrimTitle();
}
```

## A generic leaf is also a Mocha message

A Mocha message cannot have type parameters, whatever the leaf returns. These examples also require `Mocha.Mediator`.

```csharp
using Foam;

namespace Projects;

public static partial class Types
{
    [Step]
    public sealed partial record GetTypeName<T> : Mocha.Mediator.IQuery<string>
    {
        private string Execute() => typeof(T).Name;
    }
}
```

```text wrap
The generic leaf 'GetTypeName' has an unsupported signature. Found 'string Execute()'. It is also a message. Move the message interface to a step without type parameters that calls this one. See https://chillicream.com/docs/foam/diagnostics/foam505 or docs/diagnostics/foam505.md in the Foam package.
```

Declare the message on a composition that calls the leaf with a concrete type:

```csharp
using Foam;

namespace Projects;

public sealed record Project(int Id);

public static partial class Types
{
    [Step]
    public sealed partial record GetTypeName<T>
    {
        private string Execute() => typeof(T).Name;
    }
}

[Step]
public sealed partial record GetProjectTypeName : Mocha.Mediator.IQuery<string>
{
    private IStep<string> Execute() => Types.GetTypeName<Project>();
}
```

# What not to do

Do not hide an `IStep<T>` inside a data object so Foam stops recognizing it as a child. That does not give Foam a child to track in the plan. If you need to pass multiple steps, compose them before passing the resulting work into the wrapper.

# Related

- [FOAM103: Invalid Execute result signature](./foam103.md): `Execute()` has a return type or parameter list Foam does not support.
- [FOAM104: Non-positional step input storage](./foam104.md): the step does not use its own positional inputs directly.
- [FOAM506: Incorrect wrapper child execution](./foam506.md): a successful path does not run the child exactly once.
- [FOAM507: Recovery inside open wrapper contract](./foam507.md): which handlers a wrapper can have for the errors of its child.
- [FOAM508: Omitted wrapper child](./foam508.md): a call does not pass a wrapper's required child.
- [Wrap one step in another](../wrapping-steps.md) and [Dispatch a step through Mocha](../hosting.md#mocha).
