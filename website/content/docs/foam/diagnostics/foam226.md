---
title: "FOAM226"
metaTitle: "FOAM226: ParallelForEach without asynchronous work - Foam"
description: "ParallelForEach without asynchronous work: what this Foam build warning means and how to fix it."
---

**ParallelForEach without asynchronous work.** This is a build warning. Your build still succeeds.

# What you saw

```text wrap
'ParallelForEach(Lines, ...)' in 'Stock.PriceOrder' runs one item at a time. 'Products.GetPrice(line)' never suspends, and ParallelForEach does not use extra threads. Use 'ForEach', or make the step asynchronous if it does I/O. See https://chillicream.com/docs/foam/diagnostics/foam226 or docs/diagnostics/foam226.md in the Foam package.
```

# Why it fires

`ParallelForEach` overlaps the items while they wait. It starts each item on the current thread and does not use `Task.Run`, so a step that never suspends runs to its end before the next item starts. This differs from `Parallel.ForEach`, and the loop is not faster than `ForEach`.

Foam warns only when it can prove that the body runs synchronously. Foam proves this only for synchronous, non-generic steps of the same project, `Ok` and `Error`, composed with `Then`, `Do`, `Map`, `ForEach`, `Validate` and query clauses (`from`, `let`, `where`, `select`). A synchronous step is a leaf step with a synchronous `Execute`, or a composition that follows the same rule.

Foam does not prove it for any other operator, for example `WhenAll`, `Provide`, a nested `ParallelForEach` or a conditional. It also does not prove it for a generic or hand-written step, for a step from another assembly, or for a recursive step.

# How to fix it

```csharp
using System.Collections.Immutable;
using Foam;
using static Foam.Flow;

namespace Stock;

public static partial class Products
{
    [Step] public sealed partial record GetPrice(int Line)
    {
        private int Execute() => Line * 10;
    }
}

[Step] public sealed partial record PriceOrder(int[] Lines)
{
    private IStep<ImmutableArray<int>> Execute() => ParallelForEach(Lines, line => Products.GetPrice(line));
}
```

Use `ForEach` for work that does not wait. It gives the same results in the same order.

```csharp
using System.Collections.Immutable;
using Foam;
using static Foam.Flow;

namespace Stock;

public static partial class Products
{
    [Step] public sealed partial record GetPrice(int Line)
    {
        private int Execute() => Line * 10;
    }
}

[Step] public sealed partial record PriceOrder(int[] Lines)
{
    private IStep<ImmutableArray<int>> Execute() => ForEach(Lines, line => Products.GetPrice(line));
}
```

If the step does I/O, keep `ParallelForEach` and await the I/O in the step.

```csharp
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

namespace Stock;

public interface IPrices
{
    ValueTask<int> FindAsync(int line, CancellationToken cancellationToken);
}

public static partial class Products
{
    [Step] public sealed partial record GetPrice(int Line)
    {
        private ValueTask<int> Execute(IPrices prices, CancellationToken cancellationToken)
            => prices.FindAsync(Line, cancellationToken);
    }
}

[Step] public sealed partial record PriceOrder(int[] Lines)
{
    private IStep<ImmutableArray<int>> Execute() => ParallelForEach(Lines, line => Products.GetPrice(line));
}
```

# What not to do

Do not add `await Task.Yield()` or `Task.Run` only to silence the warning. It adds work for every item, and the step still does not wait for I/O.

# Related

- [FOAM227: Invalid maxDegreeOfParallelism](./foam227.md)
- [FOAM512: Scoped resource used at the same time](./foam512.md)
- [Composition](../composition/index.md)
