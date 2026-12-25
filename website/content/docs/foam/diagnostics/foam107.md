---
title: "FOAM107"
metaTitle: "FOAM107: Reserved step member name - Foam"
description: "Reserved step member name: what this Foam build error means and how to fix it."
---

**Reserved step member name.** This is a build error.

# What you saw

```text wrap
'Check' declares reserved member 'Plan'. Foam reserves 'Plan' on this step. Rename 'Plan' to a non-reserved name and update its uses. See https://chillicream.com/docs/foam/diagnostics/foam107 or docs/diagnostics/foam107.md in the Foam package.
```

# Why it fires

Foam generates a static `Plan` property on each step, and other members for results, errors and Mocha messages. A name you declare cannot also name a generated member. Foam reserves `Plan`, `Result` and `RunAsync` on every step, `Error` on every step that can fail and on a wrapper that is not generic, and `Handler` on a Mocha message. Rename your declaration and update the code that refers to it.

A parameter named `Error`, including a positional input, hides `Flow.Error` inside the step. A property, field or other member named `Error` conflicts with the generated `Error` type. Foam reserves `Error` on every step that declares or can return a failure, whether the failures are declared or open, on a [wrapper](../wrapping-steps.md) that is not generic, and on a Mocha message whose response is the step's generated `Result`. Any other step can keep the name.

The generated `Error` type also hides a type of your own that is named `Error`, in the namespace of the step or an imported one. Foam reports each place where the code of the step uses the short name. [Name your type in full](#the-step-uses-your-own-type-named-error) there. Code outside the step still finds your type.

`RunAsync` is the name of the generated entry. An input, property, field, nested type or type parameter with this name conflicts. A method conflicts only if it has the signature of the entry: exactly one parameter of type `StepContext`, passed by value, and no type parameters. A helper such as `RunAsync(int attempt)` is allowed, and so is a step type named `RunAsync`.

`Replace` is not reserved. If your step declares or inherits a member named `Replace`, or its own code uses that name, Foam leaves out the generated `Replace` method.

# How to fix it

Compile each example separately.

## The step declares `Plan`

An input named `Plan` creates a property with that name. An authored property or method named `Plan` also conflicts, even in another part of the same partial record.

```csharp
using Foam;

[Step]
public sealed partial record Check(int Plan)
{
    private Result<int> Execute() => Flow.Ok(Plan);
}
```

Rename the input and its uses. Update named arguments at the call sites too.

```csharp
using Foam;

[Step]
public sealed partial record Check(int CheckValue)
{
    private Result<int> Execute() => Flow.Ok(CheckValue);
}
```

## The step inherits an authored `Plan`

Rename the member on the base record. Foam points to that member when it is in source, or to the step name when the base record is in a referenced assembly. A `Plan` that Foam generated on the base step is not a conflict.

```csharp
using Foam;

public record CheckSettings
{
    protected int Plan => 42;
}

[Step]
public sealed partial record Check : CheckSettings
{
    private Result<int> Execute() => Flow.Ok(Plan);
}
```

```csharp
using Foam;

public record CheckSettings
{
    protected int PlannedQuantity => 42;
}

[Step]
public sealed partial record Check : CheckSettings
{
    private Result<int> Execute() => Flow.Ok(PlannedQuantity);
}
```

## The step type or a type parameter is named `Plan`

Foam reports the same diagnostic for these names, even though the message says “member.” Rename the step or type parameter and update its uses.

```csharp
using Foam;

[Step]
public sealed partial record Plan(int Quantity)
{
    private Result<int> Execute() => Flow.Ok(Quantity);
}
```

```csharp
using Foam;

[Step]
public sealed partial record ReadQuantity(int Quantity)
{
    private Result<int> Execute() => Flow.Ok(Quantity);
}
```

The same rule applies to the type parameter on this wrapper:

```csharp
using Foam;

[Step]
public sealed partial record Forward<Plan>(IStep<Plan> Next)
{
    private IStep<Plan> Execute() => Next;
}
```

```csharp
using Foam;

[Step]
public sealed partial record Forward<TValue>(IStep<TValue> Next)
{
    private IStep<TValue> Execute() => Next;
}
```

## A leaf that can fail uses `Error`

Foam generates a nested `Error` type for the declared failures. Rename the input, not the failure it carries.

```csharp
using Foam;

public sealed record InvalidQuantity(int Quantity);

[Step]
public sealed partial record RejectQuantity(InvalidQuantity Error)
{
    private Result<int> Execute() => Flow.Error(Error);
}
```

```csharp
using Foam;

public sealed record InvalidQuantity(int Quantity);

[Step]
public sealed partial record RejectQuantity(InvalidQuantity Rejection)
{
    private Result<int> Execute() => Flow.Error(Rejection);
}
```

An input or `Execute` parameter named `Error` also hides an `Error(...)` call, because C# finds that name before it finds `Flow.Error`. Foam reports FOAM107 for the name instead of reporting the call. The same rule applies to a property or field named `Error`, which conflicts with the generated type, and to a composition that calls `Error(...)`. A leaf that never returns `Error(...)` can keep an `Error` member.

```csharp
using Foam;
using static Foam.Flow;

public sealed record InvalidQuantity(int Quantity);

[Step]
public sealed partial record RejectQuantity(int Error)
{
    private Result<int> Execute() => Error(new InvalidQuantity(Error));
}
```

```csharp
using Foam;
using static Foam.Flow;

public sealed record InvalidQuantity(int Quantity);

[Step]
public sealed partial record RejectQuantity(int Quantity)
{
    private Result<int> Execute() => Error(new InvalidQuantity(Quantity));
}
```

## A composition with an escaping failure uses `Error`

Foam also needs `Error` when a failure can escape the composition. Rename your input to resolve FOAM107 and any C# errors about the duplicate name. If the failure comes from a step call that uses the conflicting input, Foam can also report [FOAM206](./foam206.md) at that call. Rename the input and update the call to fix both.

```csharp
using Foam;

public sealed record InvalidQuantity(int Quantity);

[Step]
public sealed partial record RejectQuantity(int Error)
{
    private IStep<int> Execute()
        => Flow.Ok(Error).Then(quantity => quantity > 0
            ? Flow.Ok(quantity)
            : Flow.Error(new InvalidQuantity(quantity)));
}
```

```csharp
using Foam;

public sealed record InvalidQuantity(int Quantity);

[Step]
public sealed partial record RejectQuantity(int RejectedQuantity)
{
    private IStep<int> Execute()
        => Flow.Ok(RejectedQuantity).Then(quantity => quantity > 0
            ? Flow.Ok(quantity)
            : Flow.Error(new InvalidQuantity(quantity)));
}
```

## A wrapper that is not generic uses `Error`

The result of such a wrapper returns the errors of its child as a `Failure`, so Foam generates an `Error` type even if the wrapper has no error of its own. A wrapper that [handles every error of its child](../wrapping-steps.md#handle-the-errors-of-the-child) has no `Failure`, and can keep the name if it has no error of its own.

```csharp
using Foam;

[Step]
public sealed partial record WithLabel(IStep<string> Next, string Error)
{
    private IStep<string> Execute() => Next.Map(text => $"{Error}: {text}");
}
```

```csharp
using Foam;

[Step]
public sealed partial record WithLabel(IStep<string> Next, string Label)
{
    private IStep<string> Execute() => Next.Map(text => $"{Label}: {text}");
}
```

A generic wrapper has no generated result. It can keep the name as long as it has no error of its own.

## The step uses your own type named `Error`

Your type can keep its name, but inside the step the short name means the generated type. The message shows both:

```text wrap
'Error' in 'CheckQuantity' names the generated type 'CheckQuantity.Error', not 'global::Projects.Error'. Foam reserves 'Error' on this step. Write 'global::Projects.Error' instead, or 'CheckQuantity.Error' if you mean the generated type. See https://chillicream.com/docs/foam/diagnostics/foam107 or docs/diagnostics/foam107.md in the Foam package.
```

C# often reports an error at the same place, such as CS0117, CS0266 or CS1729. It does not when the generated type fits too, as in `typeof(Error)` or `value is Error`. Such code would compile and use the wrong type.

```csharp
using Foam;

namespace Projects;

public enum Error { TooLow }

public sealed record InvalidQuantity(Error Reason);

[Step]
public sealed partial record CheckQuantity(int Quantity)
{
    private Result<int> Execute()
        => Quantity > 0 ? Flow.Ok(Quantity) : Flow.Error(new InvalidQuantity(Error.TooLow));
}
```

Write the full name from the message:

```csharp
using Foam;

namespace Projects;

public enum Error { TooLow }

public sealed record InvalidQuantity(Error Reason);

[Step]
public sealed partial record CheckQuantity(int Quantity)
{
    private Result<int> Execute()
        => Quantity > 0 ? Flow.Ok(Quantity) : Flow.Error(new InvalidQuantity(global::Projects.Error.TooLow));
}
```

An alias with another name works too, such as `using QuantityError = Projects.Error;`. If the step inherits a property or field named `Error` from its base record, write `base.Error`.

## A Mocha message step declares `Handler`

Foam generates a `Handler` for the message step. Rename your member and keep the Mocha interface. For this and the next subsection, reference `Mocha.Mediator` as well as Foam.

```csharp
using Foam;
using Mocha.Mediator;

[Step]
public sealed partial record ReadQuantity(int Handler) : IQuery<int>
{
    private Result<int> Execute() => Flow.Ok(Handler);
}
```

```csharp
using Foam;
using Mocha.Mediator;

[Step]
public sealed partial record ReadQuantity(int StoredQuantity) : IQuery<int>
{
    private Result<int> Execute() => Flow.Ok(StoredQuantity);
}
```

## A Mocha message with a generated response declares `Result` or `Error`

When a message requests its own generated `Result` response, Foam reserves both `Result` and `Error`, even if `Execute` cannot fail. Rename your input, but keep `ReadQuantity.Result` in the interface. C# may also complain about that interface until Foam can generate the response.

```csharp
using Foam;
using Mocha.Mediator;

[Step]
public sealed partial record ReadQuantity(int Result) : IQuery<ReadQuantity.Result>
{
    private Foam.Result<int> Execute() => Flow.Ok(Result);
}
```

```csharp
using Foam;
using Mocha.Mediator;

[Step]
public sealed partial record ReadQuantity(int StoredQuantity) : IQuery<ReadQuantity.Result>
{
    private Foam.Result<int> Execute() => Flow.Ok(StoredQuantity);
}
```

An input named `Error` needs the same repair:

```csharp
using Foam;
using Mocha.Mediator;

[Step]
public sealed partial record ReadQuantity(int Error) : IQuery<ReadQuantity.Result>
{
    private Result<int> Execute() => Flow.Ok(Error);
}
```

```csharp
using Foam;
using Mocha.Mediator;

[Step]
public sealed partial record ReadQuantity(int StoredQuantity) : IQuery<ReadQuantity.Result>
{
    private Result<int> Execute() => Flow.Ok(StoredQuantity);
}
```

## Outside names that the generated `Plan` hides

These are name lookup problems, not FOAM107. The generated property can change what C# selects inside the step:

- With `using static Config;`, `Flow.Ok(Plan)` can return a result containing the step's plan instead of an integer (`CS0029`). Use `Config.Plan` to read the setting.
- With `using Plan = Config;`, `Flow.Ok(Plan.Plan)` can resolve the first `Plan` to the generated property (`CS1061`, sometimes with [FOAM301](./foam301.md)). Use a different alias, such as `Settings`, and write `Settings.Plan`.
- With an extension property named `Plan`, `this.Plan` can select the generated static property (`CS0176`). Rename the extension property and update the access.

# What not to do

Do not escape a conflicting input as `@Plan`. C# still gives the property the name `Plan`. Moving the member to another partial declaration also leaves it on the same step.

# Related

- [FOAM101: Invalid step record declaration](./foam101.md) and [FOAM104: Non-positional step input storage](./foam104.md): other declaration errors.
- [FOAM108: Reserved step type name](./foam108.md): `Steps` and `StepExtensions` are reserved for generated types.
- [FOAM602: Multiple message interfaces](./foam602.md) and [FOAM603: Message entry precondition](./foam603.md): other message declaration errors.
- [Inspect and rewrite runtime plans](../execution-plans.md) and [Dispatch a step through Mocha](../hosting.md#mocha).
