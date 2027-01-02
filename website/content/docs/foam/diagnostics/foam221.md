---
title: "FOAM221"
metaTitle: "FOAM221: ForEach of the collection - Foam"
description: "ForEach of the collection: what this Foam build error means and how to fix it."
---

**ForEach of the collection.** This is a build error.

# What you saw

```text wrap
'Lines.ForEach(line => Orders.Write.Reserve(line))' in 'Stock.ReserveOrder' does not run steps. C# selects 'System.Collections.Generic.List<int>.ForEach(System.Action<int>)'. Write 'ForEach(Lines, ...)'. See https://chillicream.com/docs/foam/diagnostics/foam221 or docs/diagnostics/foam221.md in the Foam package.
```

# Why it fires

Collections such as `List<T>` and `ImmutableList<T>` have their own `ForEach(Action<T>)`. C# allows an invocation that produces a value in an `Action<T>` lambda, but discards that value. When the value is a step, it is constructed and discarded, not run.

# How to fix it

```csharp
using System.Collections.Generic;
using System.Collections.Immutable;
using Foam;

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
    private IStep<ImmutableArray<int>> Execute() => Lines.ForEach(line => Orders.Write.Reserve(line));
}
```

Call `Flow.ForEach` and pass the collection as the first argument. With `using static Foam.Flow`, you can write `ForEach(Lines, ...)`.

To overlap the items instead, use `ParallelForEach`, but only if the step waits for I/O and everything the items share, such as a transaction or a `DbContext`, is safe for concurrent use.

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

- [FOAM220: Steps that never run](./foam220.md)
- [Composition](../composition/index.md)
