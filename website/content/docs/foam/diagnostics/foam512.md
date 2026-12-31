---
title: "FOAM512"
metaTitle: "FOAM512: Scoped resource used at the same time - Foam"
description: "Scoped resource used at the same time: what this Foam build warning means and how to fix it."
---

**Scoped resource used at the same time.** This is a build warning. Your build still succeeds.

# What you saw

For two branches of `WhenAll`:

```text wrap
'Customers.Load()' and 'Prices.Load()' use scoped resource 'Transaction' at the same time. WhenAll runs both, and 'Transaction' is supplied outside of it. Run the steps one after the other, or supply a separate 'Transaction' inside each branch. Suppress the warning if 'Transaction' allows concurrent use. See https://chillicream.com/docs/foam/diagnostics/foam512 or docs/diagnostics/foam512.md in the Foam package.
```

For the items of `ParallelForEach`:

```text wrap
Several items of 'ParallelForEach(Lines, ...)' use scoped resource 'Transaction' at the same time. ParallelForEach overlaps its items, and 'Transaction' is supplied outside of the loop. Use 'ForEach' to run the items one after the other, or supply a separate 'Transaction' inside the body. Suppress the warning if 'Transaction' allows concurrent use. See https://chillicream.com/docs/foam/diagnostics/foam512 or docs/diagnostics/foam512.md in the Foam package.
```

# Why it fires

Steps that overlap use the same `[Scoped]` resource type from outside of them, so they could use one instance concurrently. They are two branches of `WhenAll`, or the items of `ParallelForEach`. For `WhenAll`, Foam reports the first two branches per resource type. For `ParallelForEach`, it reports each resource type once. A resource supplied inside a branch or inside the body, for example with `Provide` or a transaction wrapper, does not count as a use of the outer resource. Foam never reports `CancellationToken`.

When Foam can prove that the body runs synchronously, its items do not overlap, and Foam reports [FOAM226](./foam226.md) instead. Foam proves this only for synchronous, non-generic steps of the same project, `Ok` and `Error`, composed with `Then`, `Do`, `Map`, `ForEach`, `Validate` and query clauses (`from`, `let`, `where`, `select`). A synchronous step is a leaf step with a synchronous `Execute`, or a composition that follows the same rule.

Foam does not prove it for any other operator, for example `WhenAll`, `Provide`, a nested `ParallelForEach` or a conditional. It also does not prove it for a generic or hand-written step, for a step from another assembly, or for a recursive step. This warning can therefore appear for a body that never suspends.

A constant `maxDegreeOfParallelism: 1` does not remove the warning; write `ForEach`.

# What Foam cannot see

The check includes required and optional scoped resources of steps in the current compilation, including calls through another composition. It does not see these, in the branches of `WhenAll` or in the body of `ParallelForEach`:

- A service from the service provider, such as an injected `DbContext`.
- An object captured from outside, or passed as an argument.
- An optional scoped resource of a step in another assembly. An imported step contract lists only required resources.

A build without this warning therefore does not show that the steps are safe to overlap.

# How to fix it

Run the steps in sequence if they need to share the same instance. If they can use independent resources, supply a separate instance within each branch or inside the body. If the resource is safe for concurrent use, suppress `FOAM512` around the complete `Execute` declaration.

Here the items share the `Transaction` of `ReserveOrder`:

```csharp
using System.Collections.Immutable;
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

namespace Stock;

public sealed class Transaction;

public static partial class Orders
{
    public static partial class Write
    {
        [Step] public sealed partial record ReserveLine(int Line)
        {
            private async ValueTask<int> Execute([Scoped] Transaction transaction)
            {
                await Task.Yield();
                return Line;
            }
        }
    }
}

[Step] public sealed partial record ReserveOrder(int[] Lines)
{
    private IStep<ImmutableArray<int>> Execute() => ParallelForEach(Lines, line => Orders.Write.ReserveLine(line));
}
```

Use `ForEach` to keep one transaction for all items.

```csharp
using System.Collections.Immutable;
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

namespace Stock;

public sealed class Transaction;

public static partial class Orders
{
    public static partial class Write
    {
        [Step] public sealed partial record ReserveLine(int Line)
        {
            private async ValueTask<int> Execute([Scoped] Transaction transaction)
            {
                await Task.Yield();
                return Line;
            }
        }
    }
}

[Step] public sealed partial record ReserveOrder(int[] Lines)
{
    private IStep<ImmutableArray<int>> Execute() => ForEach(Lines, line => Orders.Write.ReserveLine(line));
}
```

If each item can have its own transaction, supply it inside the body.

```csharp
using System.Collections.Immutable;
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

namespace Stock;

public sealed class Transaction;

public static partial class Orders
{
    public static partial class Write
    {
        [Step] public sealed partial record ReserveLine(int Line)
        {
            private async ValueTask<int> Execute([Scoped] Transaction transaction)
            {
                await Task.Yield();
                return Line;
            }
        }
    }
}

[Step] public sealed partial record ReserveOrder(int[] Lines)
{
    private IStep<ImmutableArray<int>> Execute()
        => ParallelForEach(Lines, line => Provide(Orders.Write.ReserveLine(line), new Transaction()));
}
```
