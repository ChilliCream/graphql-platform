---
title: "After a Commit"
description: "Clear a cache entry or send a notification after a Foam transaction commits, or store a message with the change so you can send it later."
---

This page shows how to clear a cache entry or send a notification after a [transaction](./transactions.md) commits, and how to store a message that must reach another system. Choose where to put the work based on what happens if it never runs.

| Work                                           | If it gets lost                         | Where it goes                                               |
| ---------------------------------------------- | --------------------------------------- | ----------------------------------------------------------- |
| Clear a cache entry                            | The entry is stale until it expires     | `Finally` after the outermost transaction                   |
| Send a best-effort notification                | A user misses an update                 | A step after the outermost transaction                      |
| Send a message or an email that others rely on | The receiver never learns of the change | Store it in the same transaction and send it later (outbox) |

# Clear a cache entry

`Projects.ClearCache` removes one project from `ProjectCache`, a class in your application. The next read loads the project from the database again.

```csharp
public static partial class Projects
{
    [Step]
    public readonly partial record struct ClearCache(int Id)
    {
        private void Execute(ProjectCache cache) => cache.Remove(Id);
    }
}
```

Put the clear after the [outermost transaction](./transactions.md#nest-operations-in-a-transaction). If you clear the entry inside the transaction, another request can load the old name back into the cache before the rename commits.

`RenameAndClear` retries the whole transaction up to twice if the commit fails. With `Finally` outside `Retry`, it clears the entry only once, after the last attempt:

```csharp
[Step]
public sealed partial record RenameAndClear(int Id, string Name)
{
    private IStep<Project> Execute()
        => Transaction(new StageRename(Id, Name))
            .Retry(On<CommitFailed>(Recurs(2)))
            .Finally(Projects.ClearCache(Id));
}
```

If the caller cancels during the commit, the database can still save the new name. A step attached with `Do` would then be skipped. [`Finally`](./index.md#when-cleanup-runs) runs even after cancellation or an error. Clearing the entry when nothing changed costs only another read.

If the clear throws after a successful commit, the caller gets an exception even though the new name is saved. See [When cleanup fails](./index.md#when-cleanup-fails).

Give cache entries an expiry time too. The process can stop between the commit and the clear. Even if the clear runs, a request that read the old name before the commit can put it back in the cache afterward.

# Send a best-effort notification

If users can miss a notification, send it in a step after the outermost transaction succeeds. Don't use `Finally`: it also runs after an error or cancellation. If the message must arrive, use an [outbox](#store-a-message-with-the-change).

`Projects.Notify` calls your application's `ProjectNotifier` and turns only the expected `HttpRequestException` into a `NotificationFailed` error. `OrElse` handles errors, not thrown exceptions.

```csharp
public sealed record NotificationFailed;

public static partial class Projects
{
    [Step]
    public readonly partial record struct Notify(Project Project)
    {
        private async Task<Result<Unit>> Execute(ProjectNotifier notifier, CancellationToken cancellationToken)
        {
            try
            {
                await notifier.SendAsync(Project, cancellationToken);
                return Ok();
            }
            catch (HttpRequestException)
            {
                return Error(new NotificationFailed());
            }
        }
    }
}
```

Attach `OrElse` to `Projects.Notify` alone. If the notification fails with `NotificationFailed`, `RenameAndNotify` still returns the renamed project:

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record RenameAndNotify(int Id, string Name)
{
    private IStep<Project> Execute()
        => from project in Transaction(new StageRename(Id, Name))
           from _ in Projects.Notify(project)
               .OrElse(error => error switch { NotificationFailed => Ok(), _ => error })
           select project;
}
```

</Linq>
<Fluent>

```csharp
[Step]
public sealed partial record RenameAndNotify(int Id, string Name)
{
    private IStep<Project> Execute()
        => Transaction(new StageRename(Id, Name))
            .Do(project => Projects.Notify(project)
                .OrElse(error => error switch { NotificationFailed => Ok(), _ => error }));
}
```

</Fluent>
</SyntaxTabs>

# Store a message with the change

If another system relies on a message, you cannot afford to lose it between the commit and the send. An **outbox** is a table in the same database as the change. You write the message to that table in the same transaction. A background process sends it after the commit.

`Outbox.Add` uses the open transaction's `Lease` to store a message with the project's ID and new name. Here, `AddMessage` writes to your application's outbox table.

```csharp
public sealed record ProjectRenamed(int Id, string Name);

public static partial class Outbox
{
    [Step]
    public readonly partial record struct Add(ProjectRenamed Message)
    {
        private void Execute([Scoped] Lease lease) => lease.AddMessage(Message);
    }
}
```

`RenameAndAnnounce` calls `StageRename` and `Outbox.Add` inside one `Transaction`, so the database saves both the new name and the message or neither:

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record RenameAndAnnounce(int Id, string Name)
{
    private IStep<Project> Execute()
        => Transaction(
            from project in new StageRename(Id, Name)
            from _ in Outbox.Add(new ProjectRenamed(project.Id, project.Name))
            select project);
}
```

</Linq>
<Fluent>

```csharp
[Step]
public sealed partial record RenameAndAnnounce(int Id, string Name)
{
    private IStep<Project> Execute()
        => Transaction(
            new StageRename(Id, Name)
                .Do(project => Outbox.Add(new ProjectRenamed(project.Id, project.Name))));
}
```

</Fluent>
</SyntaxTabs>

The background process can stop after sending a message but before marking it as sent. When it starts again, it can send the same message twice. The receiver must be able to handle duplicates.

Foam has no outbox. If you use [Mocha's transactional outbox](../../mocha/reliability.md#guarantee-delivery-with-the-transactional-outbox), publish through Mocha in the step while the transaction is open, using the same `DbContext` as the change. See Mocha's [transaction requirements](../../mocha/reliability.md#transaction-requirements) and [how the receiver can handle a message only once](#handle-a-message-only-once).

# Handle a message only once

A message can arrive twice, and a caller can send the same request twice. These are different problems with different solutions. Foam has neither built in.

| What happens twice                  | Example                                                 | What helps                                                                                    |
| ----------------------------------- | ------------------------------------------------------- | --------------------------------------------------------------------------------------------- |
| The same message is delivered again | The broker didn't receive confirmation                  | [Mocha's inbox](../../mocha/reliability.md#deduplicate-messages-with-the-transactional-inbox) |
| The same request is made again      | A user clicks twice or a client retries after a timeout | An idempotency key for your application                                                       |

## What the inbox covers

Mocha's inbox tracks each `MessageId` separately for each consumer type. While it keeps that record, it skips repeat deliveries to that consumer. If a caller repeats a request, Mocha gives the new message a new `MessageId` by default, so the inbox lets it through.

The inbox works with consumers on Mocha's message bus. A step you send with `ISender` goes through the mediator, which has no inbox.

With `UseTransaction()`, Mocha opens a transaction on the `DbContext` before calling the consumer. [Use that transaction](./transactions.md#nest-operations-in-a-transaction) instead of opening another one in the step.

When the consumer returns normally, Mocha commits the transaction and the message counts as processed. If a step returns an expected error and you want Mocha to retry the message, the consumer must throw an exception so the transaction rolls back.

The inbox covers only what the consumer writes in that transaction. It can't undo an email or a payment. See Mocha's [delivery guarantees](../../mocha/reliability.md#delivery-guarantees).

## When to use an idempotency key

To recognize a repeated request, have the caller send the same **idempotency key** on every attempt. Save the key and the result in the same transaction as the change. Put a unique constraint on the key. Checking for it before the insert isn't enough: two requests can pass that check at the same time.

If the key already exists, return the earlier result instead of making the change again. If an external service such as a payment provider accepts an idempotency key, pass it the same key.
