---
title: "Transactions"
description: "Share a transaction across Foam steps, see what happens when you nest transactions, and check when it is safe to retry a failed commit."
---

This page continues the example from [`Using`](./index.md#using), where `Transactions.Begin` opens a transaction and `Transactions.Commit` saves its changes. It shows how nested steps get the open transaction and how to try again when the commit fails.

# Provide

`Provide` makes a resource available to a step and to all the steps inside it. When renaming a project, only the step that writes the new name needs the lease. Without `Provide`, the operation that renames the project would need to take the lease as an input only to pass it on to that step.

The `Projects.Write.StageName` step adds the change to the open transaction, but the change is not permanent until the transaction is committed. The `[Scoped]` attribute tells Foam to take the `Lease` from a surrounding `Provide` instead of asking the service provider for it:

```csharp
public static partial class Projects
{
    public static partial class Write
    {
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
    }
}
```

The `StageRename` operation can now call `Projects.Write.StageName` without receiving the lease itself:

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record StageRename(int Id, string Name)
{
    private IStep<Project> Execute()
        => from project in Projects.GetById(Id)
           where Projects.CanWrite(project)
           from staged in Projects.Write.StageName(project, Name)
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
        => Projects.GetById(Id)
            .Do(project => Projects.CanWrite(project))
            .Then(project => Projects.Write.StageName(project, Name));
}
```

</Fluent>
</SyntaxTabs>

When calling `StageRename`, you use `Provide` to make the lease from the surrounding `Using` available to its steps:

<SyntaxTabs>
<Linq>

```csharp
Using(
    Transactions.Begin(),
    lease =>
        from project in Provide(new StageRename(Id, Name), lease)
        from _ in Transactions.Commit(lease)
        select project)
```

</Linq>
<Fluent>

```csharp
Using(
    Transactions.Begin(),
    lease => Provide(new StageRename(Id, Name), lease)
        .Do(_ => Transactions.Commit(lease)))
```

</Fluent>
</SyntaxTabs>

Foam finds the resource by its type. If several surrounding `Provide` calls supply a resource of the same type, the nearest one wins.

The lease is available through `[Scoped]` only to the steps inside `Provide`. Since `Transactions.Commit` runs after `Provide`, it takes the lease as an input. `Provide` does not release the lease; that is still the responsibility of `Using`.

Because `Projects.Write.StageName` requires a lease, it throws an exception if it runs without a surrounding `Provide` that supplies one ([FOAM905](../diagnostics/foam905.md)).

To find such a call at build time, put `[Requires<Lease>]` on the record of `Projects.Write.StageName`, or on `Projects.Write` if every write requires a lease. Every call then has to be inside a `Provide` that supplies a lease, or the build fails with [FOAM501](../diagnostics/foam501.md). `StageRename` calls `Projects.Write.StageName` without opening the transaction, so it has to declare `[Requires<Lease>]` too. See [Require a scope](../wrapping-steps.md#require-a-scope) for a complete example.

If a step can do its work with or without the resource, make the parameter nullable, as in `[Scoped] Lease? lease`. It is `null` when no `Provide` supplies one.

# Retry a transaction

To retry a failed commit, you need to repeat the whole transaction: open it, do the work and commit it again.

`Transaction` is a [wrapper](../wrapping-steps.md), a step that runs another step. In this wrapper, `Next` is the work to run inside the transaction, and `T` is the type of value that this work returns:

<SyntaxTabs>
<Linq>

```csharp
public static partial class Operators
{
    [Step]
    public sealed partial record Transaction<T>(IStep<T> Next)
    {
        private IStep<T> Execute()
            => Using(
                Transactions.Begin(),
                lease =>
                    from value in Provide(Next, lease)
                    from _ in Transactions.Commit(lease)
                    select value);
    }
}
```

</Linq>
<Fluent>

```csharp
public static partial class Operators
{
    [Step]
    public sealed partial record Transaction<T>(IStep<T> Next)
    {
        private IStep<T> Execute()
            => Using(
                Transactions.Begin(),
                lease => Provide(Next, lease)
                    .Do(_ => Transactions.Commit(lease)));
    }
}
```

</Fluent>
</SyntaxTabs>

This runs the rename in a transaction and tries again at most twice if the commit fails:

```csharp
Transaction(new StageRename(Id, Name))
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
            from first in new StageRename(First, Name)
            from second in new StageRename(Second, Name)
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
            new StageRename(First, Name)
                .Then(new StageRename(Second, Name)));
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
            Transaction(new StageRename(First, Name))
                .Then(new StageRename(Second, Name)));
}
```

If the second project is missing, the first project keeps its new name. Nest transactions only when the inner change must survive a failure of the outer transaction.

With a database, the inner transaction needs its own connection. If it needs a row that the outer transaction has locked, it may have to wait for the outer transaction to release the lock. The outer transaction is already waiting for the inner one to finish, so neither can continue.

If an operation also needs to run on its own, it can [join an open transaction](#join-an-open-transaction) instead of always opening a new one.

# Join an open transaction

An operation can open a transaction when it runs on its own and join the caller's transaction when one is already open. Your application makes that choice in the step that opens the transaction. Foam has no joining mode and does not join transactions on its own.

In this example, `LeaseStore` opens a transaction in memory. `Join` returns a new lease that shares the list of staged changes. Only the outermost lease owns the transaction. On a joined lease, `Transactions.Commit` records that the work finished, and `Dispose` checks that it did. Neither saves nor rolls back any changes.

```csharp
public sealed class LeaseStore(ProjectStore projects)
{
    public Lease? TryOpen() => new(projects);
}

public sealed class Lease(ProjectStore projects, Lease? outer = null)
    : IDisposable
{
    private readonly List<Project> _staged = outer?._staged ?? [];
    private bool _isCommitted;
    private bool _mustRollBack;

    public Lease Join() => new(projects, this);

    public void Stage(Project project) => _staged.Add(project);

    public bool Commit()
    {
        if (_mustRollBack)
        {
            return false;
        }

        if (outer is null)
        {
            _staged.ForEach(projects.Save);
        }

        _isCommitted = true;
        return true;
    }

    public void Dispose()
    {
        if (outer is not null && !_isCommitted)
        {
            outer._mustRollBack = true;
        }
    }
}
```

If the joined work returns an error, throws or is canceled before it commits, `Using` still disposes the joined lease. `Dispose` marks the outer lease so that its `Transactions.Commit` step returns `CommitFailed`. Otherwise, an outer operation that handles the error and continues could save changes the failed operation left in the shared list.

`Transactions.BeginOrJoin` takes a [nullable scoped lease](#provide). If a surrounding `Provide` supplies one, the step calls `Join` on it. Otherwise it opens a transaction just like [`Transactions.Begin`](./index.md#write-the-steps-that-open-and-commit).

```csharp
public static partial class Transactions
{
    [Step]
    public readonly partial record struct BeginOrJoin
    {
        private Result<Lease> Execute(LeaseStore store, [Scoped] Lease? outer)
            => (outer?.Join() ?? store.TryOpen()) is { } lease
                ? Ok(lease)
                : Error(new StoreBusy());
    }
}
```

`JoinedTransaction` differs from `Transaction` only in the step it calls to get the lease:

<SyntaxTabs>
<Linq>

```csharp
public static partial class Operators
{
    [Step]
    public sealed partial record JoinedTransaction<T>(IStep<T> Next)
    {
        private IStep<T> Execute()
            => Using(
                Transactions.BeginOrJoin(),
                lease =>
                    from value in Provide(Next, lease)
                    from _ in Transactions.Commit(lease)
                    select value);
    }
}
```

</Linq>
<Fluent>

```csharp
public static partial class Operators
{
    [Step]
    public sealed partial record JoinedTransaction<T>(IStep<T> Next)
    {
        private IStep<T> Execute()
            => Using(
                Transactions.BeginOrJoin(),
                lease => Provide(Next, lease)
                    .Do(_ => Transactions.Commit(lease)));
    }
}
```

</Fluent>
</SyntaxTabs>

`RenameJoined` runs the same two renames as `RenameSeparately`, but the first rename now joins the outer transaction. If the second project is missing, neither rename is saved.

```csharp
[Step]
public sealed partial record RenameJoined(int First, int Second, string Name)
{
    private IStep<Project> Execute()
        => JoinedTransaction(
            JoinedTransaction(new StageRename(First, Name))
                .Then(new StageRename(Second, Name)));
}
```

Put `Retry` outside the outermost transaction. Retrying only the joined part cannot undo the changes its first attempt staged. The joined part also finishes before the transaction commits, so put [work that follows the commit](./after-commit.md) after the outermost transaction too.

# Check that a retry is safe

Retry a transaction only when you know that it did not commit and that all of its work can safely run again.

If the connection to the database is lost during a commit, you do not know whether the changes were saved. Retrying the transaction could save them twice.

Rolling back a transaction does not undo effects outside the database. If a step sends an email, retrying the transaction could send that email again. See [After a Commit](./after-commit.md) for how to store a message with the change and send it later.

`Retry` lets exceptions go to the caller without making another attempt. If your database throws an exception that tells you the commit definitely did not happen, catch that specific exception in `Transactions.Commit` and [turn it into an expected error](../errors/index.md#turn-an-exception-into-an-expected-error) so that `Retry` can react to it.

If only opening the transaction can fail, pass `Transactions.Begin().Retry(On<StoreBusy>(Recurs(2)))` as the first argument of `Using`.
