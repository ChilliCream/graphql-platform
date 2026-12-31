---
title: "ForEach and Recursion"
description: "Run a Foam step for every item of a collection, or write an operation that calls itself for nested data."
---

`ForEach` runs a step for every item of a collection, one after the other.

In this example, `Lines` contains the lines of an order. The `Orders.Write.Reserve` step reserves stock for one line and returns its SKU, the code that identifies the product.

<SyntaxTabs>
<Linq>

```csharp
from skus in ForEach(Lines, line => Orders.Write.Reserve(line))
select skus
```

</Linq>
<Fluent>

```csharp
ForEach(Lines, line => Orders.Write.Reserve(line))
```

</Fluent>
</SyntaxTabs>

The operation returns an `ImmutableArray` with the SKUs in the order of the lines. The first error, such as `OutOfStock`, ends the loop and is returned instead of the collected values.

The animation shows three lines, A, B and C. When B is sold out, Foam does not undo the reservation for A:

<FoamVisual name="foreach" caption="When B is sold out, C is never reserved." />

To let the items overlap, for example when each one waits for an HTTP call, use [`ParallelForEach`](./when-all.md#parallelforeach).

# Run several steps for each item

The lambda you pass to `ForEach` can combine steps in the same way as an operation. In this example, `NotifyOwners` loads each project by its ID and passes the project to `Projects.NotifyOwner`, which sends a message to the owner of that project.

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record NotifyOwners(ImmutableArray<int> Ids)
{
    private IStep<Unit> Execute()
        => ForEach(Ids, id =>
            from project in Projects.GetById(id)
            from sent in Projects.NotifyOwner(project)
            select sent);
}
```

</Linq>
<Fluent>

```csharp
[Step]
public sealed partial record NotifyOwners(ImmutableArray<int> Ids)
{
    private IStep<Unit> Execute()
        => ForEach(Ids, id => Projects.GetById(id)
            .Then(project => Projects.NotifyOwner(project)));
}
```

</Fluent>
</SyntaxTabs>

`Projects.NotifyOwner` returns no value, so there is nothing for `ForEach` to collect and the operation returns `IStep<Unit>`. The query can also end with `select Projects.NotifyOwner(project)` to run that step without naming its result.

If a step in the loop requires a condition, [check each item inside the loop](../conditions/branches-and-loops.md#check-each-item-in-a-loop).

# Do not loop over steps with Select or List.ForEach

A collection's `Select` returns a sequence of steps instead of running them. Foam reports the warning [FOAM220](../diagnostics/foam220.md). Creating steps in the `ForEach` method of a `List<T>` fails the build with [FOAM221](../diagnostics/foam221.md). In both cases, use Foam's `ForEach(Lines, ...)` instead, which comes from `using static Foam.Flow;`.

# Recursion

An operation can call itself, which is called recursion. This example notifies the owners of all projects in a folder and its subfolders, using the following `Folder` type:

```csharp
public sealed record Folder(
    ImmutableArray<int> ProjectIds,
    ImmutableArray<Folder> Folders);
```

`NotifyOwners` takes a list of project IDs and notifies the owner of each project. `NotifyFolder` calls `NotifyOwners` for the current folder and then calls itself for each subfolder:

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record NotifyFolder(Folder Folder)
{
    private IStep<Unit> Execute()
        => from own in new NotifyOwners(Folder.ProjectIds)
           from nested in ForEach(
               Folder.Folders, child => new NotifyFolder(child))
           select nested;
}
```

</Linq>
<Fluent>

```csharp
[Step]
public sealed partial record NotifyFolder(Folder Folder)
{
    private IStep<Unit> Execute()
        => new NotifyOwners(Folder.ProjectIds)
            .Then(_ => ForEach(
                Folder.Folders, child => new NotifyFolder(child)));
}
```

</Fluent>
</SyntaxTabs>

Every recursive operation needs a path that ends without calling itself again. Here, the recursion ends at a folder without subfolders because `ForEach` has no items to process.

If Foam can determine that an operation never ends, the build fails with [FOAM203](../diagnostics/foam203.md). Foam checks the code, not the data. A folder that contains itself would still cause `NotifyFolder` to call itself without end.

## Very deep data

When recursion goes too deep, it can use up the stack, so for very deep data, use a loop in a single step instead.

Before each recursive call, Foam checks whether there is enough stack space left. If there is not enough space, `ExecuteAsync` throws an `InvalidOperationException` with the code [FOAM927](../diagnostics/foam927.md) rather than returning an expected error.

This check cannot cover every case, so a stack overflow can still occur and end the process.
