---
title: "FOAM219"
metaTitle: "FOAM219: Unsupported query clause - Foam"
description: "Unsupported query clause: what this Foam build error means and how to fix it."
---

**Unsupported query clause.** This is a build error.

# What you saw

```text wrap
'App.SortTitles' cannot compose query clause 'orderby title'. 'OrderByClause' is not a Foam query clause. Perform that data operation in a leaf returning a value or a 'Result<T>'. Compose that leaf at this site. See https://chillicream.com/docs/foam/diagnostics/foam219 or docs/diagnostics/foam219.md in the Foam package.
```

# Why it fires

A Foam query runs steps, and each `from` binds one successful value, even when that value is a collection. Foam can build a plan from `from`, `let`, `where` (a step that checks a value), and a final `select`, but it cannot model sorting, joining, grouping, or restarting a query with a continuation.

# How to fix it

Put collection operations in a leaf that returns a value or `Result<T>`. Call that leaf with `from` to use its successful value in the composition.

## `orderby`

This query tries to order the items in `Titles`, but `title` would be the whole array. C# also reports `CS1061` because the query source has no `OrderBy` method.

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record SortTitles(string[] Titles)
{
    private IStep<string[]> Execute() => from title in Flow.Ok(Titles) orderby title select title;
}
```

Sort the array in a leaf, then select the sorted result.

```csharp
using System;
using System.Linq;
using Foam;
using static App.Steps;

namespace App;

[Step]
public sealed partial record OrderTitles(string[] Titles)
{
    private Result<string[]> Execute() => Flow.Ok(Titles.OrderBy(title => title, StringComparer.Ordinal).ToArray());
}

[Step]
public sealed partial record SortTitles(string[] Titles)
{
    private IStep<string[]> Execute() => from sorted in OrderTitles(Titles) select sorted;
}
```

## `join`

A Foam query does not join collections returned by steps. C# also reports `CS1936` for the missing `Join` method.

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record FindBilledOrders(int[] Orders, int[] Invoices)
{
    private IStep<int[]> Execute()
        => from order in Flow.Ok(Orders)
           join invoice in Flow.Ok(Invoices) on order equals invoice
           select order;
}
```

Match the order IDs against the invoice order IDs in a leaf.

```csharp
using System.Linq;
using Foam;
using static App.Steps;

namespace App;

[Step]
public sealed partial record MatchOrderIds(int[] Orders, int[] Invoices)
{
    private Result<int[]> Execute()
        => Flow.Ok((from order in Orders
                    join invoice in Invoices on order equals invoice
                    select order).ToArray());
}

[Step]
public sealed partial record FindBilledOrders(int[] Orders, int[] Invoices)
{
    private IStep<int[]> Execute() => from matches in MatchOrderIds(Orders, Invoices) select matches;
}
```

## `join ... into`

The `into` in a group join is part of the `join` clause, not a query continuation. C# also reports `CS1936` for the missing `GroupJoin` method.

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record CountOrderInvoices(int[] Orders, int[] Invoices)
{
    private IStep<int[]> Execute()
        => from order in Flow.Ok(Orders)
           join invoice in Flow.Ok(Invoices) on order equals invoice into matches
           select matches.Count();
}
```

Group the matching invoice IDs in a leaf and return one count per order.

```csharp
using System.Linq;
using Foam;
using static App.Steps;

namespace App;

[Step]
public sealed partial record CountInvoiceMatches(int[] Orders, int[] Invoices)
{
    private Result<int[]> Execute()
        => Flow.Ok((from order in Orders
                    join invoice in Invoices on order equals invoice into matches
                    select matches.Count()).ToArray());
}

[Step]
public sealed partial record CountOrderInvoices(int[] Orders, int[] Invoices)
{
    private IStep<int[]> Execute() => from counts in CountInvoiceMatches(Orders, Invoices) select counts;
}
```

## `group ... by`

A Foam query cannot end with `group`. C# also reports `CS1936` for the missing `GroupBy` method.

```csharp
using System.Linq;
using Foam;

namespace App;

[Step]
public sealed partial record IndexTitles(string[] Titles)
{
    private IStep<ILookup<int, string>> Execute() => from title in Flow.Ok(Titles) group title by title.Length;
}
```

Build the lookup in a leaf and return it as one value.

```csharp
using System.Linq;
using Foam;
using static App.Steps;

namespace App;

[Step]
public sealed partial record GroupTitles(string[] Titles)
{
    private Result<ILookup<int, string>> Execute() => Flow.Ok(Titles.ToLookup(title => title.Length));
}

[Step]
public sealed partial record IndexTitles(string[] Titles)
{
    private IStep<ILookup<int, string>> Execute() => from groups in GroupTitles(Titles) select groups;
}
```

## `group ... by ... into`

When `group` has a continuation, Foam quotes the `into` part and highlights the query body. C# also reports `CS1936` for the missing `GroupBy` method.

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record FindTitleLengths(string[] Titles)
{
    private IStep<int[]> Execute()
        => from title in Flow.Ok(Titles)
           group title by title.Length into titlesByLength
           select titlesByLength.Key;
}
```

Group and project the keys in the same leaf.

```csharp
using System.Linq;
using Foam;
using static App.Steps;

namespace App;

[Step]
public sealed partial record GetLengthKeys(string[] Titles)
{
    private Result<int[]> Execute()
        => Flow.Ok((from title in Titles
                    group title by title.Length into titlesByLength
                    select titlesByLength.Key).ToArray());
}

[Step]
public sealed partial record FindTitleLengths(string[] Titles)
{
    private IStep<int[]> Execute() => from lengths in GetLengthKeys(Titles) select lengths;
}
```

## `select ... into`

A projection may compute a value, but it cannot start another part of the Foam query with `into`.

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record MeasureTitle(string Title)
{
    private IStep<int> Execute() => from title in Flow.Ok(Title) select title.Trim() into trimmed select trimmed.Length;
}
```

If the continuation just gives a calculation a name, use `let` and keep one final `select`.

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record MeasureTitle(string Title)
{
    private IStep<int> Execute() => from title in Flow.Ok(Title) let trimmed = title.Trim() select trimmed.Length;
}
```

# Related

- [Query composition](../composition/then-do-map.md#use-an-earlier-value): bind step results and name calculations with supported clauses.
- [FOAM201: Unrecognized plan construct](./foam201.md): an expression has no supported plan form.
- [FOAM206: Unexpected operation binding](./foam206.md): C# binds a supported query clause to a different method than Foam expected.
