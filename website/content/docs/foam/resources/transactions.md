---
title: "Transactions"
description: "Share a transaction across Foam steps, see what happens when you nest transactions, and check when it is safe to retry a failed commit."
---

This page continues the example from [`Using`](./index.md#using), where `Begin` opens a transaction and `Commit` saves its changes. It shows how nested steps get the open transaction and how to try again when the commit fails.

# Provide

`Provide` makes a resource available to a step and to all the steps inside it. When renaming a project, only the step that writes the new name needs the lease. Without `Provide`, the operation that renames the project would need to take the lease as an input only to pass it on to that step.

The `StageName` step adds the change to the open transaction, but the change is not permanent until the transaction is committed. The `[Scoped]` attribute tells Foam to take the `Lease` from a surrounding `Provide` instead of asking the service provider for it:

```csharp
[Step]
public readonly partial record struct StageName(
    [Requires<Writable>] Project Project, string Name)
{
    private Project Execute([Scoped] Lease lease)
    {
        var updated = Project with { Name = Name };
        lease.Stage(updated);
        return updated;
    }
}
```

The `StageRename` operation can now call `StageName` without receiving the lease itself:

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record StageRename(int Id, string Name)
{
    private IStep<Project> Execute()
        => from project in GetProjectById(Id)
           where CanWrite(project)
           from staged in StageName(project, Name)
           select staged;
}
```

</Linq>
<Fluent>

```csharp
[Step]
public sealed partial record StageRename(int Id, string Name)
{
    private IStep<Project> Execute()
        => GetProjectById(Id)
            .Do(project => CanWrite(project))
            .Then(project => StageName(project, Name));
}
```

</Fluent>
</SyntaxTabs>

When calling `StageRename`, you use `Provide` to make the lease from the surrounding `Using` available to its steps:

<SyntaxTabs>
<Linq>

```csharp
Using(
    Begin(),
    lease =>
        from project in Provide(StageRename(Id, Name), lease)
        where Commit(lease)
        select project)
```

</Linq>
<Fluent>

```csharp
Using(
    Begin(),
    lease => Provide(StageRename(Id, Name), lease)
        .Do(_ => Commit(lease)))
```

</Fluent>
</SyntaxTabs>

Foam finds the resource by its type. If several surrounding `Provide` calls supply a resource of the same type, the nearest one wins.

The lease is available through `[Scoped]` only to the steps inside `Provide`. Since `Commit` runs after `Provide`, it takes the lease as an input. `Provide` does not release the lease; that is still the responsibility of `Using`.

Because `StageName` requires a lease, it throws an exception if it runs without a surrounding `Provide` that supplies one ([FOAM905](../diagnostics/foam905.md)).

To find such a call at build time, put `[Requires<Lease>]` on the record of `StageName`. Every call then has to be inside a `Provide` that supplies a lease, or the build fails with [FOAM501](../diagnostics/foam501.md). `StageRename` calls `StageName` without opening the transaction, so it has to declare `[Requires<Lease>]` too. See [Require a scope](../wrapping-steps.md#require-a-scope) for a complete example.

If a step can do its work with or without the resource, make the parameter nullable, as in `[Scoped] Lease? lease`. It is `null` when no `Provide` supplies one.

# Retry a transaction

To retry a failed commit, you need to repeat the whole transaction: open it, do the work and commit it again.

`Transaction` is a [wrapper](../wrapping-steps.md), a step that runs another step. In this wrapper, `Next` is the work to run inside the transaction, and `T` is the type of value that this work returns:

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record Transaction<T>(IStep<T> Next)
{
    private IStep<T> Execute()
        => Using(
            Begin(),
            lease =>
                from value in Provide(Next, lease)
                where Commit(lease)
                select value);
}
```

</Linq>
<Fluent>

```csharp
[Step]
public sealed partial record Transaction<T>(IStep<T> Next)
{
    private IStep<T> Execute()
        => Using(
            Begin(),
            lease => Provide(Next, lease)
                .Do(_ => Commit(lease)));
}
```

</Fluent>
</SyntaxTabs>

This runs the rename in a transaction and tries again at most twice if the commit fails:

```csharp
Transaction(StageRename(Id, Name))
    .Retry(On<CommitFailed>(Recurs(2)))
```

Errors from the rename itself, such as `AccessDenied`, go straight to the caller without a retry. See [`Retry`](../errors/retry.md) for more about choosing errors and waits.

With `Retry` outside `Transaction`, each attempt opens a new transaction, and the failed one is released before the next attempt starts. A retry inside the transaction would reuse a transaction that may already be broken or may still hold some of the changes.

# Nest operations in a transaction

The operation that opens a transaction owns it. To save several changes together, call `Transaction` only in the outermost operation. A reusable operation like `StageRename` uses the lease from the surrounding [`Provide`](#provide). It neither opens nor commits a transaction.

`RenameBoth` gives two projects the same name in one transaction. If the second project is missing, `StageRename` returns `ProjectNotFound` and neither rename is saved.

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record RenameBoth(int First, int Second, string Name)
{
    private IStep<Project> Execute()
        => Transaction(
            from first in StageRename(First, Name)
            from second in StageRename(Second, Name)
            select second);
}
```

</Linq>
<Fluent>

```csharp
[Step]
public sealed partial record RenameBoth(int First, int Second, string Name)
{
    private IStep<Project> Execute()
        => Transaction(
            StageRename(First, Name)
                .Then(StageRename(Second, Name)));
}
```

</Fluent>
</SyntaxTabs>

Nesting `Transaction` calls gives you two independent transactions. Foam does not join them, and the build does not report the nesting. In `RenameSeparately`, the inner `Transaction` opens its own lease and commits the first rename before the second one starts:

```csharp
[Step]
public sealed partial record RenameSeparately(int First, int Second, string Name)
{
    private IStep<Project> Execute()
        => Transaction(
            Transaction(StageRename(First, Name))
                .Then(StageRename(Second, Name)));
}
```

If the second project is missing, the first project keeps its new name. Nest transactions only when the inner change must survive a failure of the outer transaction.

With a database, the inner transaction needs its own connection. If it needs a row that the outer transaction has locked, it may have to wait for the outer transaction to release the lock. The outer transaction is already waiting for the inner one to finish, so neither can continue.

# Check that a retry is safe

Retry a transaction only when you know that it did not commit and that all of its work can safely run again.

If the connection to the database is lost during a commit, you do not know whether the changes were saved. Retrying the transaction could save them twice.

Rolling back a transaction does not undo effects outside the database. If a step sends an email, retrying the transaction could send that email again. See [After a Commit](./after-commit.md) for how to store a message with the change and send it later.

`Retry` lets exceptions go to the caller without making another attempt. If your database throws an exception that tells you the commit definitely did not happen, catch that specific exception in `Commit` and [turn it into an expected error](../errors/index.md#turn-an-exception-into-an-expected-error) so that `Retry` can react to it.

If only opening the transaction can fail, pass `Begin().Retry(On<StoreBusy>(Recurs(2)))` as the first argument of `Using`.
