---
title: "FOAM203"
metaTitle: "FOAM203: Endless recursion - Foam"
description: "Endless recursion: what this Foam build error means and how to fix it."
---

**Endless recursion.** This is a build error.

# What you saw

For a recursive composition with no path that returns:

```text wrap
'Countdown' never returns. Every path calls 'Countdown → Countdown' again. Add a path that returns without the recursive call. See https://chillicream.com/docs/foam/diagnostics/foam203 or docs/diagnostics/foam203.md in the Foam package.
```

For a wrapper in a cycle:

```text wrap
Wrapper 'Operators.AddOne' calls itself. Move the recursion into a step without a child input. See https://chillicream.com/docs/foam/diagnostics/foam203 or docs/diagnostics/foam203.md in the Foam package.
```

# Why it fires

A composition can call itself directly or through other compositions. Foam reports FOAM203 when it can show that a recursive step has no path that returns success or fails. A wrapper (a step with an `IStep<T>` child input) cannot itself be part of a call cycle, even if it has a path that stops.

Foam does not report endless recursion through `Timeout` or an imported handwritten wrapper without a value-preserving contract: the wrapper may let the run end without the recursive child returning. If the run keeps recursing without unwinding the stack, it can end with [FOAM927](./foam927.md) instead.

# How to fix it

## Every path calls back into the cycle

`Countdown` calls itself even after `Remaining` reaches zero. Compile each example separately. This one reports FOAM203:

```csharp
using Foam;

[Step]
public sealed partial record Countdown(int Remaining)
{
    private IStep<int> Execute() => new Countdown(Remaining - 1);
}
```

Add a base case that returns without recursing. Each recursive call moves toward it. This program prints `0`:

```csharp
using System;
using Foam;
using static Foam.Flow;

var result = await new StepExecutor().ExecuteAsync(new Countdown(3));
Console.WriteLine(result.Value);

[Step]
public sealed partial record Countdown(int Remaining)
{
    private IStep<int> Execute() => Remaining <= 0 ? Ok(0) : new Countdown(Remaining - 1);
}
```

## A wrapper is part of the cycle

`Operators.AddOne` has a base case and can stop, but it calls itself while forwarding its child input. Foam reports FOAM203 on the wrapper:

```csharp
using Foam;

public static partial class Operators
{
    [Step]
    public sealed partial record AddOne(IStep<int> Child, bool Stop)
    {
        private IStep<int> Execute() => Stop ? Child.Map(value => value + 1) : Operators.AddOne(Child, true);
    }
}
```

Keep the wrapper outside the cycle. Put recursive calls in a composition with ordinary inputs, then wrap that composition at the call site. This program prints `1`:

```csharp
using System;
using Foam;
using static Foam.Flow;

var result = await new StepExecutor().ExecuteAsync(Operators.AddOne(new Countdown(3)));
Console.WriteLine(result.Value);

public static partial class Operators
{
    [Step]
    public sealed partial record AddOne(IStep<int> Child)
    {
        private IStep<int> Execute() => Child.Map(value => value + 1);
    }
}

[Step]
public sealed partial record Countdown(int Remaining)
{
    private IStep<int> Execute() => Remaining <= 0 ? Ok(0) : new Countdown(Remaining - 1);
}
```

# Related

- [Compose recursive steps](../composition/for-each.md#recursion): give the recursion a base case and use `ExecuteAsync`.
- [FOAM927: Recursion too deep](./foam927.md): diagnose cycles in the input data or deep recursion at run time.
