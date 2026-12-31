---
title: "Entity Framework Core"
description: "Use an Entity Framework Core transaction as a resource in Foam, and turn a failed PostgreSQL commit into an error that Retry can handle."
---

With Entity Framework Core, the resource is the database transaction itself, an `IDbContextTransaction`. These versions of `Transactions.Begin` and `Transactions.Commit` work with your own `DbContext`, called `AppDbContext` in this example:

```csharp
public static partial class Transactions
{
    [Step]
    public readonly partial record struct Begin
    {
        private async ValueTask<IDbContextTransaction> Execute(
            AppDbContext database, CancellationToken cancellationToken)
        {
            // Forget what an earlier try loaded or changed.
            database.ChangeTracker.Clear();
            return await database.Database
                .BeginTransactionAsync(cancellationToken);
        }
    }
}

public static partial class Transactions
{
    [Step]
    public readonly partial record struct Commit(IDbContextTransaction Lease)
    {
        private async ValueTask Execute(CancellationToken cancellationToken)
            => await Lease.CommitAsync(cancellationToken);
    }
}
```

The `Using` call has the same form, but the steps inside the transaction read and write through `AppDbContext` rather than through a `Lease`. They must use the same scoped `AppDbContext` as `Transactions.Begin` and run one after the other. Because they use the same context, their changes belong to the transaction and you can leave out `Provide`.

`CommitAsync` does not save tracked changes, so you need to call `SaveChangesAsync` before `Transactions.Commit` runs. You can do this in each step that writes or in a single step after all the changes have been made.

Every attempt uses the same `DbContext`. Rolling back the transaction does not reset what the context tracks, so without `Clear`, a second attempt could save a change twice.

But `Clear` makes the context forget everything it tracks, even on the first attempt. Do not use this version of `Transactions.Begin` if the context holds unsaved changes from before the transaction.

Open the transaction once, in the outermost operation. If you [nest `Transaction` calls](./transactions.md#nest-operations-in-a-transaction) on the same `AppDbContext`, the build does not report it, but `BeginTransactionAsync` throws an `InvalidOperationException` when the inner transaction starts.

To [join an open transaction](./transactions.md#join-an-open-transaction), have `Transactions.Begin` check `database.Database.CurrentTransaction` instead of taking a `[Scoped]` lease. If a transaction is already open, do not call `ChangeTracker.Clear()`. Return a lease that neither commits nor disposes the transaction. The operation that opened it is responsible for both. As with the `Lease` in that example, joined work that does not finish must keep the outer transaction from committing. Otherwise an outer operation that handles the error saves the changes the joined work already wrote.

# Retry a commit in PostgreSQL

The `Transactions.Commit` step for Entity Framework Core throws an exception when the commit fails, so `Retry` does not react to it. The following version returns a `CommitFailed` error when PostgreSQL reports a serialization failure during the commit:

```csharp
public static partial class Transactions
{
    [Step]
    public readonly partial record struct Commit(IDbContextTransaction Lease)
    {
        private async ValueTask<Result<Unit>> Execute(
            CancellationToken cancellationToken)
        {
            try
            {
                await Lease.CommitAsync(cancellationToken);
                return Ok();
            }
            catch (DbException exception)
                when (exception.SqlState == "40001")
            {
                return Error(new CommitFailed());
            }
        }
    }
}
```

The PostgreSQL error code `40001` stands for a serialization failure. PostgreSQL has rolled back the transaction because of a conflict with another transaction, so nothing was saved in the database. Every other exception from the commit still reaches the caller as an exception.

PostgreSQL can also report such a failure earlier, during `SaveChangesAsync`. That exception is thrown in the step that saves, so this `catch` does not see it.
