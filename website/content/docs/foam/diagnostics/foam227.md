---
title: "FOAM227"
metaTitle: "FOAM227: Invalid maxDegreeOfParallelism - Foam"
description: "Invalid maxDegreeOfParallelism: what this Foam build error means and how to fix it."
---

**Invalid maxDegreeOfParallelism.** This is a build error.

# What you saw

```text wrap
'ParallelForEach(Lines, ...)' in 'Stock.PriceOrder' cannot run with 'maxDegreeOfParallelism: 0'. The value is neither positive nor -1. Use a positive number, or omit the argument for 'Environment.ProcessorCount'. See https://chillicream.com/docs/foam/diagnostics/foam227 or docs/diagnostics/foam227.md in the Foam package.
```

# Why it fires

`maxDegreeOfParallelism` takes the values of `ParallelOptions.MaxDegreeOfParallelism`: a positive number, or `-1` for `Environment.ProcessorCount`. `ParallelForEach` throws `ArgumentOutOfRangeException` for `0` and for a number below `-1`. Foam reports the value at build time when it is a compile-time constant; it cannot check a value that is known only at run time.

# How to fix it

```csharp
using System.Collections.Immutable;
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

namespace Stock;

public static partial class Products
{
    [Step] public sealed partial record GetPrice(int Line)
    {
        private async ValueTask<int> Execute()
        {
            await Task.Yield();
            return Line * 10;
        }
    }
}

[Step] public sealed partial record PriceOrder(int[] Lines)
{
    private IStep<ImmutableArray<int>> Execute()
        => ParallelForEach(Lines, line => Products.GetPrice(line), maxDegreeOfParallelism: 0);
}
```

Pass a positive limit, or omit the argument.

```csharp
using System.Collections.Immutable;
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

namespace Stock;

public static partial class Products
{
    [Step] public sealed partial record GetPrice(int Line)
    {
        private async ValueTask<int> Execute()
        {
            await Task.Yield();
            return Line * 10;
        }
    }
}

[Step] public sealed partial record PriceOrder(int[] Lines)
{
    private IStep<ImmutableArray<int>> Execute()
        => ParallelForEach(Lines, line => Products.GetPrice(line), maxDegreeOfParallelism: 8);
}
```

# Related

- [FOAM226: ParallelForEach without asynchronous work](./foam226.md)
- [Composition](../composition/index.md)
