---
title: "FOAM220"
metaTitle: "FOAM220: Steps that never run - Foam"
description: "Steps that never run: what this Foam build warning means and how to fix it."
---

**Steps that never run.** This is a build warning. Your build still succeeds.

# What you saw

```text wrap
'Lines.Select(line => Orders.Write.Reserve(line))' in 'Stock.ReserveOrder' creates steps that never run. 'Select' returns the steps as data. Use 'ForEach(Lines, ...)' to run a step for every item. See https://chillicream.com/docs/foam/diagnostics/foam220 or docs/diagnostics/foam220.md in the Foam package.
```

# Why it fires

LINQ's `Enumerable.Select` and `ImmutableArrayExtensions.Select` produce a sequence of step objects. Returning that sequence from `Ok` or `Map` does not execute those steps. This is a warning because a caller may deliberately consume the steps as data. It does not apply to leaves, code outside a composition, or a selector returning ordinary values.

# How to fix it

```csharp
using System.Collections.Generic;
using System.Linq;
using Foam;
using static Foam.Flow;

namespace Stock;

public static partial class Orders
{
    public static partial class Write
    {
        [Step] public sealed partial record Reserve(int Line)
        {
            private int Execute() => Line;
        }
    }
}

[Step] public sealed partial record ReserveOrder(List<int> Lines)
{
    private IStep<IEnumerable<Orders.Write.Reserve>> Execute() => Ok(Lines.Select(line => Orders.Write.Reserve(line)));
}
```

Replace the projection with `ForEach`. It composes the steps in order and stops at the first failure. If the sequence comes from a `Map` callback, use `Then` to compose the `ForEach` instead. Update callers and the declared result type if they relied on the original sequence of step objects.

To overlap the items instead, use `ParallelForEach`, but only if the step waits for I/O and everything the items share, such as a transaction or a `DbContext`, is safe for concurrent use; the message names it for a projection passed to `WhenAll`.

```csharp
using System.Collections.Generic;
using System.Collections.Immutable;
using Foam;
using static Foam.Flow;

namespace Stock;

public static partial class Orders
{
    public static partial class Write
    {
        [Step] public sealed partial record Reserve(int Line)
        {
            private int Execute() => Line;
        }
    }
}

[Step] public sealed partial record ReserveOrder(List<int> Lines)
{
    private IStep<ImmutableArray<int>> Execute() => ForEach(Lines, line => Orders.Write.Reserve(line));
}
```

# Related

- [FOAM205: Step used as data](./foam205.md)
- [FOAM221: ForEach of the collection](./foam221.md)
- [Composition](../composition/index.md)
