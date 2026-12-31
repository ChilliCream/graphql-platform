---
title: "Resources"
description: "Open a resource such as a transaction or a lock, release it even after an error, and learn what the caller gets when cleanup fails."
---

Transactions, connections and locks have to be released after use, even when something fails. Foam has three functions for this:

| Function                               | What it does                                                                 |
| -------------------------------------- | ---------------------------------------------------------------------------- |
| [`Using`](#using)                      | Opens a resource, runs steps with it and releases it when they end           |
| [`Provide`](./transactions.md#provide) | Makes a resource available to a step and to all the steps inside it          |
| [`Finally`](#finally)                  | Runs a cleanup step after other steps have ended, without opening a resource |

[Transactions](./transactions.md) uses `Provide` and shows how to try again when a commit fails. [Entity Framework Core](./entity-framework-core.md) shows the same steps for a `DbContext`. See [After a Commit](./after-commit.md) for when to clear a cache entry and how to store a message with the change.

# Using

`Using` opens a resource, runs steps with it and releases it when they end, much like the `using` statement in C#.

In this example, `Transactions.Begin` opens a transaction, and the variable `lease` holds it. `Transactions.Commit` saves the changes after `RenameProject` has successfully renamed the project. The `Using` method comes from `using static Foam.Flow;`.

<SyntaxTabs>
<Linq>

```csharp
Using(
    Transactions.Begin(),
    lease =>
        from project in new RenameProject(Id, Name)
        from _ in Transactions.Commit(lease)
        select project)
```

</Linq>
<Fluent>

```csharp
Using(
    Transactions.Begin(),
    lease => new RenameProject(Id, Name)
        .Do(_ => Transactions.Commit(lease)))
```

</Fluent>
</SyntaxTabs>

`Using` disposes the lease exactly once, whether the steps succeed, return an expected error, throw an exception or are canceled. It never commits the transaction for you. If `RenameProject` returns `ProjectNotFound`, `Transactions.Commit` does not run, but the lease is still disposed.

If `Transactions.Begin` returns an expected error or throws an exception, there is nothing to release. The rename does not run, and the caller receives the error or exception.

`Using` controls how long the transaction stays open, not which writes belong to it. This example assumes that the store used by `RenameProject` already takes part in the transaction. [`Provide`](./transactions.md#provide) shows how to write steps that do.

<FoamVisual name="using" caption="The frame shows how long the lease is open." />

## Write the steps that open and commit

`Transactions.Begin` and `Transactions.Commit` are ordinary steps that you write for your own database or store. In this example, your application defines a `Lease` class that represents an open transaction and a `LeaseStore` service that opens it.

`Transactions.Begin` returns the lease, or the expected error `StoreBusy` when no transaction is available. `Transactions.Commit` returns `CommitFailed` when the commit is rejected and nothing is saved.

```csharp
public sealed record StoreBusy;

public sealed record CommitFailed;

public static partial class Transactions
{
    [Step]
    public readonly partial record struct Begin
    {
        private Result<Lease> Execute(LeaseStore store)
            => store.TryOpen() is { } lease
                ? Ok(lease)
                : Error(new StoreBusy());
    }
}

public static partial class Transactions
{
    [Step]
    public readonly partial record struct Commit(Lease Lease)
    {
        private Result<Unit> Execute()
            => Lease.Commit() ? Ok() : Error(new CommitFailed());
    }
}
```

If `Transactions.Commit` returns `CommitFailed`, the caller receives that error instead of the renamed project.

The `Lease` class in this example implements `IDisposable`, so Foam can call `Dispose` when `Using` ends. Foam does not roll back the transaction itself. The lease is responsible for discarding any changes that were not committed, as it does here.

## Release a resource with your own step

You can pass a third argument to `Using`: a lambda that receives the resource and returns the step that releases it. A lock, for example, may need to be handed back to the service that gave it out. For a lock that you release by disposing its handle, see [Locks](./locks.md).

The `Projects.Lock` step prevents others from changing the project and returns a `ProjectLock`:

```csharp
Using(
    Projects.Lock(Id),
    handle => new RenameProject(Id, Name),
    handle => Projects.Unlock(handle))
```

The `Projects.Unlock` step returns the lock to `LockStore`, the service that manages the locks:

```csharp
public static partial class Projects
{
    [Step]
    public readonly partial record struct Unlock(ProjectLock Lock)
    {
        private void Execute(LockStore locks) => locks.Release(Lock);
    }
}
```

Without a release step, the resource must implement `IDisposable` or `IAsyncDisposable`. If it implements neither interface and the `Using` is inside an operation, the build fails with [FOAM504](../diagnostics/foam504.md). If it implements both, Foam calls `DisposeAsync`.

When you provide a release step, Foam runs that step instead of disposing the resource itself. When one `Using` is inside another, Foam releases the inner resource first.

# Finally

`Finally` runs a step after the preceding steps have ended, whether they end in success, an expected error, an exception or cancellation.

This example imports a project from an uploaded file. When the store is busy, `Files.Import` returns the expected error `StoreBusy`, which triggers a retry. Once the import attempts are over, `Files.Delete` tries to delete the uploaded file.

This is safe only because the upload is a temporary file that can be discarded even if the import fails or is canceled. If you still need the file after a failed import, do not delete it in `Finally`.

```csharp
Files.Import(Path)
    .Retry(On<StoreBusy>(Recurs(2)))
    .Finally(Files.Delete(Path))
```

If you open the thing that needs cleaning up in the same operation, use [`Using`](#using).

## Finally and Retry

With `Finally` after `Retry`, `Files.Delete` runs once, when the last attempt is over, even if every attempt has failed. With `Finally` before `Retry`, it runs after every attempt:

```csharp
// Wrong here: runs Files.Delete after every attempt.
Files.Import(Path)
    .Finally(Files.Delete(Path))
    .Retry(On<StoreBusy>(Recurs(2)))
```

If the first attempt returns `StoreBusy` and `Files.Delete` succeeds in deleting the file, the second attempt has nothing to import.

# When cleanup runs

`Using` and `Finally` clean up whether the steps succeed, return an expected error, throw an exception or are canceled.

A cleanup step receives a `CancellationToken` that is never canceled, so it can finish even when the caller has canceled the operation. This also applies to the release step of `Using`.

# When cleanup fails

An exception from cleanup reaches the caller, even when the steps before it succeeded. This applies to disposing a resource, running a release step and running a `Finally` step. Inside an operation, a release step or a `Finally` step that can return an expected error causes the build to fail with [FOAM503](../diagnostics/foam503.md).

Here is what the caller gets when cleanup throws an exception:

| Before cleanup, your steps | The caller gets                                                                                                                                             |
| -------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------- |
| succeeded                  | The exception from cleanup. An `OperationCanceledException` arrives inside a `CleanupException`, so that it does not look as if the operation was canceled. |
| returned an expected error | `CleanupException`, with the error in `BodyFailure`                                                                                                         |
| threw or were canceled     | `CleanupException`, with the exception in `BodyException`                                                                                                   |

The `InnerException` of a `CleanupException` holds the exception from cleanup. If the steps succeeded, their changes may already be saved even though the caller gets an exception.

If a cleanup failure does no harm, catch it inside the cleanup step and log it, so that the caller still gets the result. A temporary file that cannot be deleted because another process still uses it is such a case. A lock that stays locked is not, so that failure should reach the caller.

`Files.Delete` catches only the exception that `File.Delete` throws in this case:

```csharp
public static partial class Files
{
    [Step]
    public readonly partial record struct Delete(string Path)
    {
        private void Execute(ILogger<Delete> logger)
        {
            try
            {
                File.Delete(Path);
            }
            catch (IOException exception)
            {
                logger.LogWarning(
                    exception, "Could not delete {Path}", Path);
            }
        }
    }
}
```
