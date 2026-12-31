---
title: "WhenAll and ParallelForEach"
description: "Let Foam steps or the items of a collection wait at the same time, and learn what happens when one of them fails."
---

Both functions let steps overlap while they wait, for example for an HTTP call. `WhenAll` takes two to four different steps. `ParallelForEach` runs the same step for every item of a collection.

# WhenAll

`WhenAll` lets two to four steps overlap, so that they do not wait for each other. In this example, `Projects.Fetch` loads a project over HTTP and `Projects.CountMembers` asks another service for its number of members. Both need only the project ID:

<SyntaxTabs>
<Linq>

```csharp
from both in WhenAll(Projects.Fetch(Id), Projects.CountMembers(Id))
let project = both.Item1
let members = both.Item2
select $"{project.Name}, {members} members"
```

</Linq>
<Fluent>

```csharp
WhenAll(Projects.Fetch(Id), Projects.CountMembers(Id))
    .Map((project, members) => $"{project.Name}, {members} members")
```

</Fluent>
</SyntaxTabs>

In LINQ, the values arrive in a single tuple, and `let` gives each part a name. In the fluent version, the values arrive as separate lambda parameters.

## How the steps overlap

`WhenAll` starts the steps in the order you write them, without creating extra threads. The next step starts when the previous one waits for asynchronous work or has succeeded, so only asynchronous work can overlap. If a step fails without waiting, the remaining steps are not started.

<FoamVisual name="whenall" caption="Both steps wait for their calls at the same time. If one fails, the other is asked to cancel." />

## When a step fails

If a step fails, Foam asks the steps that are still running to cancel. Cancellation is only a request, so `WhenAll` still waits until every step it started has finished.

If several steps return an error, you get the one that comes first in the list, no matter which step finishes first. If a step throws for any reason other than being canceled, the caller gets the exception instead. If the caller cancels the run and no step has failed, `WhenAll` throws an `OperationCanceledException` with the token of the caller.

## Check a value from WhenAll

To check one of the values, give it a name first: with `let` in LINQ, or as a lambda parameter in the fluent version. Then pass that name to the check and to the step that needs it. [Conditions](../conditions/branches-and-loops.md#check-a-value-from-whenall) shows an example.

# ParallelForEach

`ParallelForEach` runs a step for every item and lets the items overlap while they wait. In this example, `Projects.Fetch` loads one project over HTTP, and the operation fetches many projects, with up to eight requests running at once:

<SyntaxTabs>
<Linq>

```csharp
from projects in ParallelForEach(
    Ids, id => Projects.Fetch(id), maxDegreeOfParallelism: 8)
select projects
```

</Linq>
<Fluent>

```csharp
ParallelForEach(
    Ids, id => Projects.Fetch(id), maxDegreeOfParallelism: 8)
```

</Fluent>
</SyntaxTabs>

## Limit how many items run

The `maxDegreeOfParallelism` parameter limits how many items can run at once. If you leave it out, the limit is the number of processors. In a container with a single processor, the items then run one at a time, so set the limit yourself for steps that wait for a network call. A good value is what the other side allows, such as the size of its connection pool. The limit must be at least 1. Any other number throws an `ArgumentOutOfRangeException`, and a constant one already fails the build with [FOAM227](../diagnostics/foam227.md). Only `-1` is allowed too, and it means the default.

Each loop has its own limit. If you put one `ParallelForEach` inside another, the two limits multiply.

## Results and errors

The results are in the same order as the input items, even if a later item finishes first. Once Foam sees an error, it stops starting new items and asks the items that are still running to cancel.

## Only waiting overlaps

`ParallelForEach` does not make calculations faster because it uses no extra threads. A step that never waits runs to completion before the next item starts. If Foam can tell that this is the case, the build shows the warning [FOAM226](../diagnostics/foam226.md). Use [`ForEach`](./for-each.md) instead.

# Scoped services in overlapping steps

Do not use the same `DbContext` in steps that can overlap. `AddDbContext` registers the context as a scoped service by default, so two steps in `WhenAll` or `ParallelForEach` that request the same context share one instance (see [services of the run](../running-steps.md#services-and-scopes)). That instance can only run one query at a time.

Run these steps one after the other instead, for example with `ForEach`, or let each step create its own context with Entity Framework Core's `IDbContextFactory`.

You can also open a context for each item with [`Using`](../resources/index.md#using) and pass it to the steps inside with [`Provide`](../resources/transactions.md#provide). In this complete example, `PriceContext` stands for your `DbContext`:

```csharp
using System;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

namespace Shop;

public sealed class PriceContext : IAsyncDisposable
{
    public async ValueTask<int> FindAsync(
        string sku, CancellationToken cancellationToken)
    {
        await Task.Yield();
        return sku.Length;
    }

    public ValueTask DisposeAsync() => default;
}

public interface IPriceContextFactory
{
    PriceContext Create();
}

public static partial class Prices
{
    [Step]
    public sealed partial record OpenContext
    {
        private PriceContext Execute(IPriceContextFactory factory)
            => factory.Create();
    }
}

public static partial class Prices
{
    [Step]
    public sealed partial record Get(string Sku)
    {
        private ValueTask<int> Execute(
            [Scoped] PriceContext context, CancellationToken cancellationToken)
            => context.FindAsync(Sku, cancellationToken);
    }
}

[Step]
public sealed partial record GetPrices(string[] Skus)
{
    private IStep<ImmutableArray<int>> Execute()
        => ParallelForEach(
            Skus,
            sku => Using(
                Prices.OpenContext(),
                context => Provide(Prices.Get(sku), context)));
}
```

If you put `Provide` around the loop instead, all items share one context, and Foam reports the warning [FOAM512](../diagnostics/foam512.md). Foam cannot see a context that the steps get from the service provider, so it does not warn you about that case.
