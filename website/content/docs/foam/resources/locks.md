---
title: "Locks"
description: "Use a lock to run one operation at a time per project, limit the wait and release the lock when the work ends."
---

This page shows how to run one rename at a time for each project without making other projects wait. `ProjectLocks` belongs to your application, not to Foam. Register it as a singleton so that every request uses the same set of locks.

# Take a lock by project ID

`ProjectLocks` keeps one `SemaphoreSlim` per project ID. Only one caller can hold the lock at a time. `LockAsync` waits for its turn and returns an `IDisposable` handle that releases the lock.

`Users` counts both the caller holding the lock and those waiting for it. When the last one leaves, `ProjectLocks` removes the entry. The `lock` statements protect the dictionary, not the work on the project.

```csharp
public sealed class ProjectLocks
{
    private readonly Dictionary<int, Entry> _entries = [];

    public async ValueTask<IDisposable> LockAsync(
        int id, CancellationToken cancellationToken)
    {
        Entry? entry;
        lock (_entries)
        {
            if (!_entries.TryGetValue(id, out entry))
            {
                entry = new Entry();
                _entries.Add(id, entry);
            }

            entry.Users++;
        }

        try
        {
            await entry.Gate.WaitAsync(cancellationToken);
        }
        catch
        {
            Leave(id, entry);
            throw;
        }

        return new Handle(this, id, entry);
    }

    private void Leave(int id, Entry entry)
    {
        lock (_entries)
        {
            entry.Users--;
            if (entry.Users == 0)
            {
                _entries.Remove(id);
            }
        }
    }

    private sealed class Entry
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public int Users { get; set; }
    }

    private sealed class Handle(ProjectLocks locks, int id, Entry entry)
        : IDisposable
    {
        public void Dispose()
        {
            entry.Gate.Release();
            locks.Leave(id, entry);
        }
    }
}
```

`Projects.Wait` does nothing but wait for the lock. It passes the cancellation token through to `WaitAsync` so that the caller can stop waiting.

```csharp
public static partial class Projects
{
    [Step]
    public readonly partial record struct Wait(int Id)
    {
        private ValueTask<IDisposable> Execute(
            ProjectLocks locks, CancellationToken cancellationToken)
            => locks.LockAsync(Id, cancellationToken);
    }
}
```

# Limit the wait, not the work

`WithProjectLock` is a [wrapper](../wrapping-steps.md#write-a-wrapper) that holds the lock while `Next` runs. It applies [`Timeout`](../errors/timeout.md) to `Projects.Wait` alone, so the one-second limit does not apply to `Next`.

```csharp
public static partial class Operators
{
    [Step]
    public sealed partial record WithProjectLock<T>(IStep<T> Next, int Id)
    {
        private IStep<T> Execute()
            => Using(
                Projects.Wait(Id).Timeout(TimeSpan.FromSeconds(1)),
                _ => Next);
    }
}
```

After one second, `Timeout` requests cancellation and waits for `Projects.Wait` to finish. If `WaitAsync` stops because of the time limit, the caller gets `TimedOut`. If it stops because the caller canceled, the cancellation reaches the caller instead. In both cases the wait ended without acquiring the lock.

The lock can become available just as the time runs out. If `WaitAsync` succeeds, `Timeout` keeps the successful result. [`Using`](./index.md#using) gets the handle and disposes it when the work ends, whether the work succeeds, returns an error, throws an exception or is canceled.

# Hold the lock through the commit

`RenameLocked` puts the lock around the whole [transaction and its retries](./transactions.md#retry-a-transaction). It takes the lock once and releases it after the last attempt, so another rename cannot start between attempts or before a successful commit.

```csharp
[Step]
public sealed partial record RenameLocked(int Id, string Name)
{
    private IStep<Project> Execute()
        => Transaction(new StageRename(Id, Name))
            .Retry(On<CommitFailed>(Recurs(2)))
            .WithProjectLock(Id);
}
```

Load the project inside the lock, as `StageRename` does here. A project you loaded before waiting may already be out of date by the time you get the lock.

# Know the limits

- The lock works only in one process. With several servers, let the database decide which write can proceed. Lock the row inside the transaction or check a version when you save.
- The lock is not reentrant. If an operation asks for the same project ID twice without releasing the first lock, it waits for itself. With this wrapper, the second wait ends with `TimedOut`.
- If an operation needs two locks, always take them in the same order, for example the smaller project ID first. Otherwise two operations can each hold the lock the other needs.
