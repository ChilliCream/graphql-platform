---
title: Migrate Mocha from 16.8 to 16.9
description: "Migration guide for Mocha v16.8 to v16.9: the Postgres outbox transaction ID column and per-transaction delivery of outbox messages."
---

Update every `Mocha.*` package in the application to version 16.9 before applying these changes.

The entries apply to applications that use the Postgres outbox.

# Schema changes

## The Postgres outbox table has a transaction ID column

The `OutboxMessage` entity has a new nullable property `TransactionId` and an index on (`TransactionId`, `Id`). Add a migration and apply it before the new version starts:

```shell
dotnet ef migrations add AddOutboxTransactionId
dotnet ef database update
```

The equivalent SQL for the default names is:

```sql
ALTER TABLE "outbox_messages" ADD COLUMN "transaction_id" uuid NULL;
CREATE INDEX "ix_outbox_messages_transaction_id" ON "outbox_messages" ("transaction_id", "id");
```

- Version 16.8 and earlier run against the migrated table, so migrate first and deploy second.
- Rows written before the update have no transaction ID and are delivered one by one.
- Applications that use `EnsureCreated` on an existing database must add the column and index with the SQL above.

# Behavioral breaking changes

## The Postgres outbox delivers messages per transaction

The outbox processor now dispatches the messages of one transaction in the order they were published. A message that fails holds back the later messages of the same transaction until it is dispatched. Other transactions are not affected.

See [How the outbox processor works](../reliability.md#how-the-outbox-processor-works).

While instances of version 16.8 or earlier and instances of version 16.9 process the same outbox table, the messages of a transaction can be delivered out of order, and a message can be delivered twice. Stop every instance of version 16.8 or earlier before the first instance of version 16.9 starts to avoid both.

## A Postgres outbox dispatch keeps its transaction open for a batch

An outbox worker claims up to 100 messages of one transaction in a database transaction, dispatches them one after the other, and deletes the rows in the same transaction. The transaction, its row lock, and its database connection are held until every message of the batch is dispatched. In 16.8 a worker claimed and dispatched one message per transaction.

The session is idle in transaction while the batch is dispatched. When `idle_in_transaction_session_timeout` in PostgreSQL, or the idle transaction timeout of a connection pooler, is shorter than the dispatch of a batch, the database ends the session during the batch. The rows of the messages the broker accepted cannot be deleted, and those messages are dispatched again. Make handlers safe to run more than once for the same message, or configure the [transactional inbox](../reliability.md#deduplicate-messages-with-the-transactional-inbox).
