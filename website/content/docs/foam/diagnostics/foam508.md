---
title: "FOAM508"
metaTitle: "FOAM508: Omitted wrapper child - Foam"
description: "Omitted wrapper child: what this Foam build error means and how to fix it."
---

**Omitted wrapper child.** This is a build error.

# What you saw

```text wrap
'new Operators.Verify(Limit: 10)' omits child input 'Next'. 'Orders.Operators.Verify' has no explicit child argument here. Pass the child directly as argument 'Next'. See https://chillicream.com/docs/foam/diagnostics/foam508 or docs/diagnostics/foam508.md in the Foam package.
```

# Why it fires

A composition must explicitly supply the `IStep<T>` child that its wrapper runs, even when C# lets the call omit that argument. Without the child at the call site, Foam cannot build its part of the plan or determine which failures it can return.

# How to fix it

## A constructor call omits the child

C# accepts this call because `Next` is marked `[Optional]`. Passing `Limit` does not supply the child.

```csharp
using System.Runtime.InteropServices;
using Foam;

namespace Orders;

public static partial class Operators
{
    [Step]
    public sealed partial record Verify([Optional] IStep<int> Next, int Limit = 10)
    {
        private IStep<int> Execute() => Next;
    }
}

[Step]
public sealed partial record VerifyOrder
{
    private IStep<int> Execute() => new Operators.Verify(Limit: 10);
}
```

Pass the child. The corrected code calls the factory, whose parameters are `next` and `limit`; a constructor call uses the declared names, `Next` and `Limit`. The same fix applies to a wrapper from a referenced assembly.

```csharp
using System.Runtime.InteropServices;
using Foam;

namespace Orders;

public static partial class Orders
{
    [Step]
    public sealed partial record ReadQuantity(int Quantity)
    {
        private Result<int> Execute() => Flow.Ok(Quantity);
    }
}

public static partial class Operators
{
    [Step]
    public sealed partial record Verify([Optional] IStep<int> Next, int Limit = 10)
    {
        private IStep<int> Execute() => Next;
    }
}

[Step]
public sealed partial record VerifyOrder
{
    private IStep<int> Execute() => Operators.Verify(next: Orders.ReadQuantity(42), limit: 10);
}
```

## A factory call omits the child

An explicit default on the wrapper input can also make it optional in the generated factory. Here `Operators.Verify(10)` supplies only `limit`.

```csharp
using Foam;

namespace Orders;

public static partial class Operators
{
    [Step]
    public sealed partial record Verify(int Limit, IStep<int> Next = default!)
    {
        private IStep<int> Execute() => Next;
    }
}

[Step]
public sealed partial record VerifyOrder
{
    private IStep<int> Execute() => Operators.Verify(10);
}
```

Pass the child to the factory. If you own the wrapper, make `Next` required as well. That removes the null default, which also causes C# warning `CS8625` in this generated factory. When a wrapper has a generated extension method, its receiver already supplies the child.

```csharp
using Foam;

namespace Orders;

public static partial class Orders
{
    [Step]
    public sealed partial record ReadQuantity(int Quantity)
    {
        private Result<int> Execute() => Flow.Ok(Quantity);
    }
}

public static partial class Operators
{
    [Step]
    public sealed partial record Verify(int Limit, IStep<int> Next)
    {
        private IStep<int> Execute() => Next;
    }
}

[Step]
public sealed partial record VerifyOrder
{
    private IStep<int> Execute() => Operators.Verify(10, Orders.ReadQuantity(42));
}
```

# Related

- [FOAM204: Unmatched step argument](./foam204.md): an argument is present but matches no input.
- [FOAM404: Unnamed postcondition argument](./foam404.md): a check has no named value to attach its fact to.
- [FOAM105: Non-value step input](./foam105.md) and [FOAM106: Factory parameter name collision](./foam106.md): the error is in the input declaration.
- [FOAM505: Invalid wrapper signature](./foam505.md): the wrapper does not declare a supported child contract.
- [Wrap one step in another](../wrapping-steps.md): supply the child as a factory argument or as the receiver of a generated extension method.
