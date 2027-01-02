---
title: Migrate Mocha from 16.7 to 16.8
description: "Migration guide for Mocha v16.7 to v16.8: RabbitMQ publisher confirms, publish and start timeouts, connection and consumer recovery, the Postgres outbox transaction ID column, the Postgres scheduled message lease and endpoint address columns, Postgres outbox retry rules and per-transaction delivery, keyed outbox processors, Entity Framework Core registration changes, source generator changes, saga events that fault on a missing saga instance, and the health check, log, and trace changes that monitoring depends on."
---

Update every `Mocha.*` package in the application to version 16.8 before applying these changes.

Entries that name RabbitMQ, the Postgres outbox, or Azure Service Bus apply to applications that use them. All other entries apply to every transport.

# Schema changes

## The Postgres scheduled messages table has two new columns

The `scheduled_messages` table has the new nullable columns `leased_until` and `endpoint_address`. Add an EF Core migration and apply it before you start the new version. Without them the application cannot store a scheduled message and the scheduler cannot read the table. A scheduled message is now due by the clock of the application and no longer by the clock of the database.

This entry applies to applications that use `AddPostgresScheduledMessages()`.

```shell
dotnet ef migrations add AddScheduledMessageColumns
dotnet ef database update
```

The equivalent SQL for the default names is:

```sql
ALTER TABLE "scheduled_messages" ADD COLUMN "leased_until" timestamp with time zone NULL;
ALTER TABLE "scheduled_messages" ADD COLUMN "endpoint_address" text NULL;
```

- The clock of the application is the `TimeProvider` registered in its services, or the system clock.
- `scheduled_time` keeps the time a message was scheduled for. An attempt to dispatch the message sets `leased_until` instead.
- A delayed redelivery now goes to the queue whose handler failed. Earlier versions sent the redelivery of a published message to every subscriber, so handlers that had succeeded ran again.
- `endpoint_address` holds the address of the queue or exchange that a stored message is sent to. Dispatch middleware that changes only the `DestinationAddress` of the envelope no longer redirects a stored message, unless the message is a reply or a fault on its way to the requester.
- The endpoint address names the host, port, and virtual host of the broker. After one of them has changed, or in an instance that names the broker differently, only a delayed redelivery cannot be sent, and it stays in the table. Any other message is then sent to the destination of its envelope, by an instance that has an endpoint for that destination.
- A row that was stored before the update has no endpoint address and goes to the destination of its envelope.
- Earlier versions ignore both columns, so migrate first and deploy second. During a rolling update a message that fails can be tried twice within 10 seconds, and a delayed redelivery that an instance of an earlier version sends still reaches every subscriber.
- Applications that use `EnsureCreated` on an existing database must add the columns with the SQL above.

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

- Earlier versions run against the migrated table, so migrate first and deploy second.
- Rows written before the update have no transaction ID and are delivered one by one.
- While instances of an earlier version and instances of this version process the same outbox table, the messages of a transaction can be delivered out of order, and a message can be delivered twice. Stop every instance of an earlier version before the first instance of this version starts to avoid both.
- Applications that use `EnsureCreated` on an existing database must add the column and index with the SQL above.

# API breaking changes

## RabbitMQ topology resources are provisioned with their connection

`IRabbitMQResource.ProvisionAsync` and the `ProvisionAsync` methods of `RabbitMQQueue`, `RabbitMQExchange`, `RabbitMQBinding`, `RabbitMQQueueBinding`, and `RabbitMQExchangeBinding` take the connection that owns the channel as a new second parameter:

```diff
-await queue.ProvisionAsync(channel, cancellationToken);
+await queue.ProvisionAsync(channel, connection, cancellationToken);
```

Assemblies that call or implement these methods must be recompiled against 16.8.

## The RabbitMQ transport requires RabbitMQ.Client 7.2.2

`Mocha.Transport.RabbitMQ` references `RabbitMQ.Client` 7.2.2. Version 16.7 referenced 7.2.0. An application that pins `RabbitMQ.Client` to a lower version gets a package downgrade error (`NU1605`) at restore. Raise the pinned version to 7.2.2 or later.

## SkipScheduler and SchedulingMiddlewareFeature are removed

`SchedulingDispatchContextExtensions.SkipScheduler()` and `SchedulingMiddlewareFeature` are removed. To send a message that has a scheduled time right away, set `context.ScheduledTime = null` in dispatch middleware registered with `before: DispatchMiddlewares.Serialization.Key`. The scheduler workers send a stored message directly to the transport and no longer set the feature.

## `OutboxMessage` takes a creation time

The `OutboxMessage` constructor now takes the creation time as a third argument, `OutboxMessage(Guid id, JsonDocument envelope, DateTime createdAt)`. Code that inserts outbox rows by hand passes the current UTC time.

## SkipOutbox and OutboxMiddlewareFeature are removed

`OutboxDispatchContextExtensions.SkipOutbox()` and `OutboxMiddlewareFeature` are removed. The outbox processor and the scheduler workers send a stored message directly to the transport and no longer set the feature. There is no replacement for sending a single dispatch to the transport without storing it in the outbox.

## `ConfigureEntityFrameworkServices` and `MessagingDbContextOptions` are internal

`ConfigureEntityFrameworkServices` and `MessagingDbContextOptions` are no longer public. To add your own services to a DbContext, use Entity Framework Core's `AddInterceptors` or `ReplaceService` when configuring the context.

## Resolve PostgreSQL outbox processors by DbContext type

`PostgresOutboxProcessor` is now registered only as a keyed singleton, with the registered DbContext type as its key. Replace unkeyed calls such as `GetRequiredService<PostgresOutboxProcessor>()` with:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Mocha.Outbox;

var processor = serviceProvider.GetRequiredKeyedService<PostgresOutboxProcessor>(
    typeof(AppDbContext));
```

The host runs an outbox processor for each context registered with `UsePostgresOutbox()`. In 16.7 it ran only the outbox processor of the context registered last. `IMessageBus` publishes and sends, and the replies and faults Mocha sends from handlers, use the outbox of the first context registered with `UsePostgresOutbox()`.

# Behavioral breaking changes

## Dispatch middleware runs once for a stored message

In 16.7 the outbox and scheduling middleware stored a message and ended the dispatch pipeline. The outbox processor and the scheduler workers then ran the whole pipeline again for the stored envelope. Dispatch middleware before the storing middleware ran twice, and dispatch middleware after it ran only at delivery.

In 16.8 the storing middleware replaces the last step of the pipeline, so the rest of the dispatch middleware runs when the message is stored. Delivery of a stored message does not run dispatch middleware.

- Dispatch middleware runs once when a message is published, sent, or scheduled.
- Dispatch middleware registered after the outbox or scheduling middleware now runs when the message is stored and no longer when it is delivered.
- The dispatch span, the dispatch metrics, and the `IMessagingDiagnosticEventListener` dispatch calls happen when the message is stored. Delivery is recorded by the `outbox send` or `scheduler send` span, which is marked as an error when the delivery fails.
- Rows that 16.7 stored in the outbox or scheduled messages table are delivered without running dispatch middleware.

## RabbitMQ sends and publishes wait for the broker's confirmation

A send or publish through the RabbitMQ transport completes when RabbitMQ has confirmed the message. In 16.7 it completed when the message was written to the connection, and a message that RabbitMQ did not accept was lost without an error. The change covers `SendAsync`, `PublishAsync`, `RequestAsync`, replies, faults, and the dispatches of the outbox and the scheduler.

What you will observe:

- A call that returns means that RabbitMQ has the message. A message for an exchange reached every queue that the exchange routes to. When no binding matches, RabbitMQ drops the message and the call still completes, as in 16.7. A message for a queue address reached that queue.
- Every call takes at least one round trip to the broker. A loop that awaits each call sends one message per round trip. To send faster, start several calls and await them together.
- While RabbitMQ cannot be reached, or blocks the connection during a memory or disk alarm, a call waits until its cancellation token is cancelled. See [A RabbitMQ send or publish waits while the broker is unavailable](#a-rabbitmq-send-or-publish-waits-while-the-broker-is-unavailable).
- A handler that sends or publishes keeps its concurrency slot while the call waits.

See [Publisher confirms](../transports/rabbitmq.md#publisher-confirms).

## RabbitMQ sends and publishes fail when the broker does not accept the message

In 16.7 a send or publish completed whether or not RabbitMQ accepted the message. In 16.8 the answer of the broker decides how the call ends. Mocha does not send a failed message again.

| What happens                                                                                                                                                                                | Outcome                                                                                                                                                                                    |
| ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| RabbitMQ rejects the message with a negative acknowledgement. This can happen when a queue is at its length limit and uses `x-overflow: reject-publish`.                                    | The call throws the `PublishException` of the RabbitMQ client. RabbitMQ rejects a published event when one of the queues of its exchange rejects it, and the other queues keep their copy. |
| The broker closes the channel with a reply code, for example `406 PRECONDITION_FAILED` for a message above the size limit, `404 NOT_FOUND` for a missing exchange, or `403 ACCESS_REFUSED`. | The call throws the exception of the RabbitMQ client (`AlreadyClosedException` or `OperationInterruptedException`) with the reply code and text of the broker.                             |
| The connection or the channel is lost before the confirmation arrives.                                                                                                                      | The call throws the exception of the RabbitMQ client. RabbitMQ may or may not have the message.                                                                                            |
| The headers of the message do not fit into one frame of the connection.                                                                                                                     | The call throws `InvalidOperationException` before the message is sent.                                                                                                                    |

What to do:

- Handle these exceptions where the application sends or publishes.
- Sending a message again after a lost connection can deliver it twice. Publishing a rejected event again delivers it once more to every queue that accepted it. Make handlers safe to run more than once for the same message, or configure the [transactional inbox](../reliability.md#deduplicate-messages-with-the-transactional-inbox) in the consuming service.
- For a subscriber queue that must not miss events, use `x-overflow: drop-head` or a dead-letter exchange instead of `reject-publish`.
- Through the Postgres outbox, each of these outcomes counts as an attempt, and the outbox dispatches the message again. See [The Postgres outbox no longer stops retrying a message](#the-postgres-outbox-no-longer-stops-retrying-a-message).

## A message for a RabbitMQ queue that does not exist is returned

This entry applies to messages whose destination is a queue address, such as `queue:orders`, and to messages that Mocha moves to an error or skipped queue. RabbitMQ now returns such a message when the queue does not exist. In 16.7 RabbitMQ dropped the message and the call completed.

- With auto-provisioning enabled for the queue, Mocha declares the queue and its bindings again and sends the message once more. A queue that is deleted while a sending application runs is created again by the next send.
- With auto-provisioning disabled for the queue, for an exclusive queue, or when the queue is still missing after it was declared, the call throws `InvalidOperationException` with the text `The broker returned the message because no queue named '<queue>' exists.`

Messages for an exchange and replies are not returned. RabbitMQ drops a message for an exchange that no binding matches, and a reply whose requester has stopped, as in 16.7.

See [Missing queues and bindings](../transports/rabbitmq.md#missing-queues-and-bindings).

## A failed RabbitMQ message is acknowledged only after it was moved

When a handler fails, Mocha sends a fault to the requester or moves the message to the error queue of its endpoint. This send now waits for the broker's confirmation. In 16.7 the received message was acknowledged as soon as the fault or the moved message was written to the connection.

When the send fails:

1. The log shows `FaultDeliveryFailed` at Error with the exception.
2. Mocha moves the received message to the skipped queue of its endpoint, and the log shows `MessageSkipped` (Warning).
3. When that send fails as well, the received message returns to its source queue and RabbitMQ delivers it again.

Each of these sends waits while RabbitMQ cannot be reached or blocks the connection, and the message keeps its concurrency slot for that time.

## RabbitMQ receive endpoints attach again on their own

In 16.7 a receive endpoint whose channel was closed while the connection stayed open did not consume again until the connection was replaced or the application restarted. This can happen when a handler exceeds the broker's [delivery acknowledgement timeout](https://www.rabbitmq.com/docs/consumers#acknowledgement-timeout) or when the queue is deleted.

In 16.8 every receive endpoint attaches again on its own, with delays of about 1 to 30 seconds between attempts. With auto-provisioning enabled it declares its queue and bindings again first. Mocha also reconnects a lost connection itself and keeps trying until the application stops, whatever the `AutomaticRecoveryEnabled` setting of the connection factory is.

What you will observe:

- The log shows `ConsumerChannelLost` or `ConsumerCancelled` (Warning) and then `ConsumerAttached` (Information). For a lost connection it shows `ConnectionLost` (Warning) and then `ConnectionReady` (Information).
- A queue that is deleted while its consuming application runs is created again when auto-provisioning is enabled.
- The health check reports an endpoint that is not attached. See [The message bus health check reports transport health](#the-message-bus-health-check-reports-transport-health).
- When the broker refuses the connection, a declaration, or the consumer the same way on every attempt, the attempts continue and are logged at Error (`ConnectionAttemptFailed`, `ConsumerAttachFailed`). This can happen when credentials changed or when the configuration of a queue differs from the existing queue. Sends and publishes wait while the dispatcher connection is not ready.
- A network path that fails without closing the connection is detected through heartbeats, after two to three minutes with the client's default interval of 60 seconds. Sends and publishes wait during that time. See [Heartbeats](../transports/rabbitmq.md#heartbeats) for a shorter interval.

See [Connection recovery](../transports/rabbitmq.md#connection-recovery).

## RabbitMQ handlers are cancelled when their connection or channel is lost

When a connection or channel is lost, Mocha cancels the `CancellationToken` of every handler that runs for a message of that channel. RabbitMQ delivers these messages again. This includes a message whose handler had finished its work but whose acknowledgement could no longer be sent. In 16.7 the token was cancelled only when the endpoint stopped.

What you will observe:

- A handler that passes its token on ends with an `OperationCanceledException` when the channel is lost, and runs again for the redelivered message. Make handlers safe to run more than once for the same message, or configure the [transactional inbox](../reliability.md#deduplicate-messages-with-the-transactional-inbox).
- A handler that ignores its token keeps its `MaxConcurrency` slot until it returns. When such handlers hold every slot, the endpoint cannot attach again. The health check reports `The consumer waits for a handler of a lost channel to return.` for its queue, and after 30 seconds the log shows `ConsumerBlockedByHandlers` at Error. Pass the token to database queries, HTTP requests, and other asynchronous operations.

See [Message handling after a connection loss](../transports/rabbitmq.md#message-handling-after-a-connection-loss).

## Messages returned to RabbitMQ count against a delivery limit set in Mocha

When an exception leaves the receive pipeline, Mocha returns the message to its queue. In 16.7, RabbitMQ 4 did not count this return against the delivery limit of a quorum queue, so a message that failed every time was delivered without end. In 16.8 the return counts when Mocha sets `x-delivery-limit` on the queue, through `MaxDeliveryLimit`, a queue argument, or `ConfigureDefaults`. Queues without such a limit behave as before.

What you will observe: RabbitMQ stops delivering such a message once it exceeds the limit. It moves the message to the dead-letter exchange of the queue, or discards it when the queue has none.

What to do: configure a dead-letter exchange on queues whose delivery limit you set in Mocha, if you need to keep these messages. See [Quorum delivery limits](../transports/rabbitmq.md#quorum-delivery-limits).

## The Postgres outbox no longer stops retrying a message

In 16.7 the Postgres outbox stopped dispatching a message after 10 attempts and delayed each attempt twice as long as the one before. In 16.8 the outbox dispatches a message until the transport accepts it.

- A message that fails is dispatched again after 10 seconds. The delay does not grow with the number of attempts.
- The `TimesSent` column still counts the attempts. It no longer limits them.
- A message that failed 10 times in 16.7 stays in the outbox table and is dispatched again after the update.
- Every failed dispatch is logged. When the attempt count of a message is a multiple of 10, the processor also writes a Critical entry in the category `Mocha.Outbox.PostgresOutboxProcessor`:

```text
Outbox message <id> (message ID <message id>, type <type>) to <destination> failed on attempt <n>. The message is retried.
```

- The 16.7 Critical entry `Message with ID <id> exhausted all 10 attempts and will not be retried.` is no longer written. Change alert rules that match it to the new text.
- A message that cannot be read or matches no endpoint is retried in the same way. A message whose type is not registered in the processing instance is delivered. Its Critical entry shows `(null)` for the message ID, the type, and the destination when the stored envelope cannot be read.
- A failed dispatch no longer ends the processing run. The processor logs the exception at Error with the text `The dispatch of outbox message <id> (message ID <message id>, type <type>) to <destination> failed on attempt <n>. The message is retried.` and continues with the next message. In 16.7 the failure was logged as `An unexpected error occurred while processing outbox event`. Change alert rules that match that text for a failed dispatch.

## The Postgres outbox delivers messages per transaction

The outbox processor now dispatches the messages of one transaction in the order they were published. A message that fails holds back the later messages of the same transaction until it is dispatched. Other transactions are not affected.

See [How the outbox processor works](../reliability.md#how-the-outbox-processor-works).

## A Postgres outbox dispatch keeps its transaction open until the broker confirms

An outbox worker claims up to 100 messages of one transaction in a database transaction, dispatches them one after the other, and deletes the rows in the same transaction. With RabbitMQ a dispatch now waits for the broker's confirmation, so the transaction, its row lock, and its database connection are held until every message of the batch is dispatched. While RabbitMQ cannot be reached or blocks the connection, the dispatch waits. In 16.7 a dispatch to RabbitMQ completed when the message was written to the connection.

The session is idle in transaction while the batch is dispatched. When `idle_in_transaction_session_timeout` in PostgreSQL, or the idle transaction timeout of a connection pooler, is shorter than the dispatch of a batch, the database ends the session during the batch. The rows of the messages the broker accepted cannot be deleted, and those messages are dispatched again. Make handlers safe to run more than once for the same message, or configure the [transactional inbox](../reliability.md#deduplicate-messages-with-the-transactional-inbox).

## The Postgres scheduler no longer stops retrying a scheduled message

This entry applies to the Postgres-backed scheduled message store that `UsePostgresScheduling()` registers. With RabbitMQ it stores scheduled messages and [redeliveries](../reliability.md#redeliver-failed-messages).

In 16.7 the scheduler stopped dispatching a scheduled message after 10 attempts and delayed each attempt twice as long as the one before. In 16.8 the scheduler dispatches a message until the transport accepts it.

- A message that fails is dispatched again after 10 seconds. The delay does not grow with the number of attempts.
- After a failed dispatch the scheduler pauses for 10 seconds before it dispatches the next message. Another due message can be up to 10 seconds late for each failing message that the scheduler tries before it.
- The scheduler first tries the due messages that it has not tried yet, by their scheduled time, and then the failed ones, in the order in which their leases ended.
- The `times_sent` column still counts the attempts. The `max_attempts` column is no longer applied.
- A message that failed 10 times in 16.7 stays in the table and is dispatched after the update. Delete the rows that must not be sent before you update:

  ```sql
  DELETE FROM scheduled_messages
  WHERE times_sent >= max_attempts;
  ```

- A scheduled message can be cancelled at any attempt count. In 16.7 a message that had used all attempts could not be cancelled.
- When the attempt count of a message is a multiple of 10, the dispatcher writes the Critical entry `Scheduled message <id> (message ID <message id>, type <type>) to <destination> failed on attempt <n>. The message is retried.` The 16.7 entry `Scheduled message <id> exhausted all 10 retry attempts and will not be retried.` is no longer written. Change alert rules that match it.
- The index on `scheduled_time` no longer has the filter `"times_sent" < "max_attempts"`. The EF Core migration for the [`leased_until` column](#the-postgres-scheduled-messages-table-has-two-new-columns) applies this change too.
- The scheduler wakes at the time the next message is due. In 16.7 it woke 1 second late for a new message and later for a retry.

See [Retry behavior](../scheduling.md#retry-behavior).

## A RabbitMQ send or publish waits while the broker is unavailable

While RabbitMQ cannot be reached, a send or publish waits for the next connection until its cancellation token is cancelled. Then it throws `OperationCanceledException`. In 16.7 a call that found no connection threw the exception of the RabbitMQ client after five connection attempts.

What to do:

- A caller that must not wait, such as an HTTP request, passes a cancellation token with a time limit.
- A call that is cancelled while it waits for its confirmation throws `OperationCanceledException`, and the broker may or may not have the message.

## At most 100 RabbitMQ sends and publishes are in flight per transport

Each send or publish uses a channel of its own on the dispatcher connection until RabbitMQ has answered. One transport instance runs at most 100 sends and publishes at the same time, or fewer when the broker allows fewer channels per connection. Further calls wait for a free channel. 16.7 had no such limit and kept at most 10 idle channels.

What you will observe:

- The dispatcher connection shows up to 100 channels in the RabbitMQ management UI. The channels stay open for the next sends.
- Code that starts many calls at once, for example with `Task.WhenAll` over a large batch, has at most 100 of them in flight. The other calls wait for a free channel.
- In measurements against a single RabbitMQ node, throughput rose up to about 32 calls in flight and not beyond.

## RequestAsync cancels a dispatch that outlasts the response timeout

The response timeout of `RequestAsync`, two minutes, now also ends the dispatch of the request. When it elapses while the request is still being dispatched, the dispatch is cancelled and `RequestAsync` throws `ResponseTimeoutException`. In 16.7 `RequestAsync` waited for the dispatch to return first. See [How to handle timeouts](../messaging-patterns.md#how-to-handle-timeouts).

## RabbitMQ requests wait for the reply consumer

A request is sent only while the reply queue of the service instance exists and its consumer is attached. While the reply consumer attaches again, for example after a connection loss, `RequestAsync` waits. The wait counts towards the response timeout.

A request that is sent before the transport has started or after it has stopped throws `InvalidOperationException` with the text `The RabbitMQ reply endpoint is not started.` Send requests only while the host runs.

## RabbitMQ startup retries for up to two minutes

When RabbitMQ cannot be reached at startup, the transport retries with delays of about 1 to 10 seconds until `StartTimeout` elapses, two minutes by default. Then the start fails. In 16.7 the start failed after five attempts, which took about 15 seconds plus the time of the attempts.

The start fails at once, without further attempts, when the broker refuses the connection or the topology: refused credentials, a failed TLS handshake, denied access to the virtual host, or a queue or exchange declaration that the broker rejects. A virtual host that has reached its connection limit refuses the connection the same way, which can happen during a rolling update. 16.7 made five attempts in these cases as well.

What you will observe:

- The host does not finish starting while the transport retries. Check that startup probes and deployment timeouts allow for `StartTimeout`, or lower it:

  ```csharp
  builder.Services
      .AddMessageBus()
      .AddRabbitMQ(transport => transport.StartTimeout(TimeSpan.FromSeconds(30)));
  ```

- `TimeSpan.Zero` makes one attempt. `Timeout.InfiniteTimeSpan` retries until the host cancels the start.
- Each failed attempt is logged as `ConnectionAttemptFailed` (Warning). A failed start is logged as `ConnectionFailed` (Error) with the exception.

`StartTimeout` applies to startup only. After startup Mocha reconnects until the application stops. See [Connection recovery](../transports/rabbitmq.md#connection-recovery).

## The generated RabbitMQ reply queue expires instead of being auto-delete

The reply queue that the transport generates per service instance (`response-<instance id>`) is declared differently:

| Property                                        | 16.7                                    | 16.8                                                                           |
| ----------------------------------------------- | --------------------------------------- | ------------------------------------------------------------------------------ |
| Auto-delete                                     | Yes                                     | No                                                                             |
| Expiry without consumers (`x-expires`)          | 30 minutes                              | 5 minutes                                                                      |
| Queue type when the transport default is quorum | Chosen by the broker                    | Quorum, with `x-quorum-initial-group-size` if configured                       |
| Removed                                         | By RabbitMQ when its consumer goes away | By Mocha when the reply endpoint stops, otherwise by RabbitMQ after the expiry |

What you will observe:

- The queue stays during a short disconnection, and replies wait in it until Mocha has reconnected. In 16.7 RabbitMQ deleted the queue when the connection was lost.
- After a process that ended without stopping the bus, the queue remains on the broker for 5 minutes.
- With auto-provisioning enabled, Mocha deletes the queue when the reply endpoint stops, also when the runtime is disposed without a stop. It waits at most 5 seconds for the deletion.
- Queue policies, dashboards, and alerts that select auto-delete queues no longer match the reply queue.

See [Temporary receive endpoints](../transports/rabbitmq.md#temporary-receive-endpoints).

## RabbitMQ receive endpoints wait for running handlers on shutdown

When the host stops, every receive endpoint stops taking new messages and waits for its running handlers until the shutdown timeout of the host elapses. Only then does Mocha cancel the `CancellationToken` of the handlers that still run, and RabbitMQ delivers their messages again. In 16.7 the token of every handler was cancelled as soon as its endpoint stopped.

What you will observe:

- A shutdown takes as long as the longest running handler, up to the shutdown timeout (`HostOptions.ShutdownTimeout`, 30 seconds by default). Closing channels and deleting the reply queue can take a few seconds longer.
- A handler that relied on its token being cancelled at the start of a shutdown now runs until it finishes or the shutdown timeout elapses.
- Set `HostOptions.ShutdownTimeout` to the time handlers may take, and keep the termination grace period of the platform, such as `terminationGracePeriodSeconds` in Kubernetes, above it.
- The log shows `ConsumerDrainStarted` (Information), `ConsumerDrainTimedOut` (Warning, when the timeout elapsed first), and `ConsumerStopped` (Information) for each endpoint.

See [Graceful shutdown](../transports/rabbitmq.md#graceful-shutdown).

## Receive endpoints start and stop in a different order

This entry applies to every transport, including custom transports. 16.7 started and stopped the receive endpoints of a transport one after the other, without regard to their kind.

- On start, a transport starts its reply endpoints first and then its other receive endpoints.
- On stop, a transport stops its other receive endpoints at the same time and then its reply endpoints.
- When the start of a transport fails, the transport stops what it has started and rethrows the failure.

For a custom transport:

- `ReceiveEndpoint.OnStopAsync` runs for several endpoints of the transport at the same time.
- The cancellation token of `ReceiveEndpoint.OnStopAsync` and `MessagingTransport.OnAfterStopAsync` bounds the wait for running handlers. It can already be cancelled when the method is called. Release the resources of the endpoint, including temporary broker resources, without it.
- When the start of the transport fails, `MessagingTransport.OnBeforeStopAsync` and `MessagingTransport.OnAfterStopAsync` run, also when `OnBeforeStartAsync` did not complete.
- Register an `IMessageBusHealthCheck` in the services of the message bus to report the state of the transport to the health check. `TransportStartedHealthCheck` reports a transport or receive endpoint that is not started.

## Disposing the runtime without stopping it cancels running handlers

When the messaging runtime is disposed while it is still started, for example because the service provider is disposed without a host stop, it stops with a cancelled token. Running handlers get no time to finish: their cancellation tokens are cancelled at once. In 16.7 the dispose stopped the runtime with a token that was never cancelled.

Cleanup still runs, each step with its own time limit:

| Transport         | Cleanup                                                             | Limit          |
| ----------------- | ------------------------------------------------------------------- | -------------- |
| RabbitMQ          | Deletes the generated reply queue.                                  | 5 seconds      |
| Postgres          | Releases its leased messages and removes its consumer registration. | 5 seconds each |
| Azure Service Bus | Removes the resources of temporary endpoints.                       | 30 seconds     |

To let handlers finish, stop the host before the service provider is disposed. A host that stops normally does this already.

## An Azure Service Bus stop that is cancelled no longer fails

When the shutdown timeout of the host elapses while an Azure Service Bus receive endpoint waits for its handlers, the endpoint now disposes its processor and completes the stop. In 16.7 the stop failed with an `OperationCanceledException`, and the resources of a temporary endpoint were not removed.

What you will observe:

- For a temporary endpoint, the forwarding subscriptions and the queue are removed after the processor is disposed. When this takes longer than 30 seconds, the log shows the Warning `Deleting the temporary resources of Azure Service Bus queue '<queue>' did not complete within 00:00:30` and the stop continues.
- Disposing the processor waits for running handlers. A handler that ignores its `CancellationToken` delays the stop until it returns.

## `UseTransaction()` uses its own DbContext

`UseTransaction()` opens the consumer transaction on the DbContext of the `AddEntityFramework<TContext>` call it is configured on. Previously it used the context of the last `AddEntityFramework<TContext>` call.

## The outbox processor checks for messages when idle

Each outbox processor now checks the database for new messages when it has not been notified for `PollingInterval`, ten seconds by default. This delivers messages committed outside Entity Framework Core, for example by another process. On .NET 8, where Mocha's Entity Framework Core interceptors are not applied, it also delivers messages written in an Entity Framework Core transaction. Configure the interval with `UsePostgresOutbox(options => options.PollingInterval = ...)`.

## Entity Framework Core services are shared across hosts

Contexts registered with `AddEntityFramework<TContext>` now share Entity Framework Core's internal service provider, and with it the model cache, across the hosts in one process, under the same rules as contexts without Mocha. In 16.7 each host had its own internal service provider.

When `OnModelCreating` depends on a value that differs per host, for example a schema injected into the context, every host uses the model that was built first, and the outbox processor of every host uses the outbox table of that model. Replace Entity Framework Core's `IModelCacheKeyFactory` with one that adds the value to the cache key. See [Alternating between multiple models with the same DbContext type](https://learn.microsoft.com/ef/core/modeling/dynamic-model).

## The source generator registers message types differently

- An assembly that publishes or sends messages through `IMessageBus` or `dbContext.Outbox(bus)` but has no handlers or sagas now gets a generated `Add{Module}()` method, which registers the message types it publishes or sends that are declared in the same assembly. Message types from a referenced assembly, such as a contracts project, are not registered by call sites. The compile-time type of the message argument decides what is registered: a call that passes the message as an interface, an abstract class, or `object` registers nothing. See [Module naming](../handler-registration.md#module-naming).
- When two referenced assemblies now generate a method with the same name, a call to it fails to compile with `CS0121`. Give one of them a distinct name with `[assembly: MessagingModule("Name")]`.
- The generated method no longer registers message types that the assembly dispatches only through the mediator (`ISender`, `IPublisher`).
- The generated method skips message types that generated code cannot reference: types that are not accessible from the whole assembly, such as private or protected nested types, file-local types, anonymous types, and types that contain a type parameter. The bus registers such a type when it is first published or sent. With `IsAotCompatible` set, that publish throws an `InvalidOperationException`.

## Saga events for a missing instance fault

An event correlated through `ICorrelatable` now faults with a `SagaInstanceNotFoundException` when no saga instance exists for its `CorrelationId`. In 16.7, the message was acknowledged without being applied and without a log entry.

A faulted event follows your [exception policies](../exception-policies.md). Without a policy, it is handled like any other failed message, see [Handle faults](../reliability.md#handle-faults). `SagaTimedOutEvent` and messages correlated only by the `saga-id` header are still acknowledged.

To keep the 16.7 behavior for a saga that expects late events after completion, opt out:

```diff
 protected override void Configure(ISagaDescriptor<OrderState> descriptor)
 {
+    descriptor.OnMissingInstance(SagaMissingInstanceBehavior.Ignore);
+
     descriptor.Initially()
         .OnEvent<OrderPlacedEvent>()
```

An event that starts a saga and carries a non-null `CorrelationId` never created an instance. It now faults instead of disappearing, so leave `CorrelationId` `null` on that event.

See [Sagas](../sagas.md#events-for-a-missing-saga-instance) for details.

## Redelivery rules see the exception of a batch handler

In 16.7, the rules that apply after the retries matched an internal exception that wraps the exception of a batch handler, so a rule such as `On<InvalidOperationException>()` decided the retries of a failed batch but not its redelivery or its way to the error queue. In 16.8 redelivery, discard, and the error queue match the exception of the handler, and a predicate receives it, as for a handler of single messages.

What you will observe:

- A message of a failed batch that a general rule such as `Default()` redelivered can now go to the error queue, when a more specific rule says so.
- A message of a failed batch that a general rule sent to the error queue or discarded can now be redelivered, when a more specific rule says so.

What to do: check the [exception policies](../exception-policies.md) of applications that have batch handlers. A predicate that reads `InnerException` to get the exception of a batch handler now gets that exception itself.

# Health check, log, and trace changes

## The message bus health check is no longer tagged live

`AddMessageBus()` registers the health check with the tag `ready`. In 16.7 it registered the tags `ready` and `live`.

- A health endpoint that filters on the `live` tag no longer runs the message bus check. With no other check tagged `live`, it answers Healthy while the application can serve the request.
- A health endpoint without a filter still runs the check, so it fails during a broker outage and during every re-attach of a consumer. Do not use it as a liveness probe.
- To keep the tags of 16.7, pass them:

  ```diff
   builder.Services
       .AddHealthChecks()
  -    .AddMessageBus();
  +    .AddMessageBus(tags: ["ready", "live"]);
  ```

See [Readiness and liveness](../hosting.md#readiness-and-liveness).

## The message bus health check times out after 10 seconds

The check gives the bus 10 seconds to answer the health request. In 16.7 the check had no timeout of its own: an unanswered health request ended after the response timeout of two minutes with a `ResponseTimeoutException`.

What you will observe:

- A health request that is not answered in time fails the check with the description `A timeout occurred while running check.`
- The health request travels through the broker and waits in a queue of the service like every other request. This can fail the check when the receive endpoint that handles the health request has a backlog of more than 10 seconds. Raise the timeout, or [target a specific endpoint](../hosting.md#target-a-specific-endpoint):

  ```csharp
  builder.Services
      .AddHealthChecks()
      .AddMessageBus(timeout: TimeSpan.FromSeconds(30));
  ```

- A health request that was not handled within the timeout expires and is dropped when it is received.
- A failed check reports the failure status of its registration. `AddMessageBus()` has the new optional parameters `name`, `failureStatus`, `tags`, and `timeout`. The default failure status is `Unhealthy`, as in 16.7.

See [Configure the health check](../hosting.md#configure-the-health-check).

## The message bus health check reports transport health

Before the check sends the health request, it runs the health checks that the transports register. When a transport is unhealthy, the check fails at once with the reason as its description, and the `Data` of the entry lists each unhealthy transport with its reason. In 16.7 the check only sent the health request.

| Reason                                                                           | Reported                                                                                                                 |
| -------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------ |
| `Transport '<name>' is not started.`                                             | Before the runtime has started and after it has stopped.                                                                 |
| `Receive endpoint '<name>' of transport '<name>' is not started.`                | While a receive endpoint of a started transport is not started.                                                          |
| `The dispatcher connection is unavailable.`                                      | RabbitMQ: while the dispatcher connection is lost.                                                                       |
| `The consumer connection is unavailable.`                                        | RabbitMQ: while the consumer connection is lost.                                                                         |
| `The broker blocks the dispatcher connection.`                                   | RabbitMQ: during a memory or disk alarm of the broker.                                                                   |
| `Queue '<queue>': The consumer is not attached.`                                 | RabbitMQ: from the loss of a channel until the endpoint consumes again. This includes the short time of every re-attach. |
| `Queue '<queue>': The consumer waits for a handler of a lost channel to return.` | RabbitMQ: while handlers of a lost channel hold every concurrency slot of the endpoint.                                  |

What to do:

- A readiness probe with a failure threshold of 1 fails during every re-attach of a consumer. Use a failure threshold of 2 or more.
- Change alerts that match the 16.7 description `Message Bus is unhealthy.` to the new descriptions.
- The Postgres and Azure Service Bus transports report only whether they and their receive endpoints are started. An outage of their broker or database shows as an unanswered health request.

See [Add the health check to ASP.NET Core](../hosting.md#add-the-health-check-to-aspnet-core).

## RabbitMQ connections have names

The two connections of a RabbitMQ transport are named `<service> <transport> consumer` and `<service> <transport> dispatcher`. The service is the service name of the host, or the process name when there is none. The transport is the name of the transport, `rabbitmq` by default. The names appear in the RabbitMQ management UI and in the broker's log.

- When the connection factory sets `ClientProvidedName`, both connections keep that name.
- With a custom `IRabbitMQConnectionProvider`, the provider names the connections.
- Change dashboards, alerts, and scripts that select the connections of the application by name.

See [Two connections per broker transport](../transports/rabbitmq.md#two-connections-per-broker-transport).

## RabbitMQ log categories, event names, and texts changed

The RabbitMQ transport writes its log entries under two new categories, and every entry has a new event name and a new text:

| 16.7 category                                      | 16.8 category                         |
| -------------------------------------------------- | ------------------------------------- |
| `Mocha.Transport.RabbitMQ.RabbitMQConsumerManager` | `Mocha.Transport.RabbitMQ.Consumer`   |
| `Mocha.Transport.RabbitMQ.RabbitMQDispatcher`      | `Mocha.Transport.RabbitMQ.Dispatcher` |

What to change:

- Log level settings and filters that name a 16.7 category. A filter on the prefix `Mocha.Transport.RabbitMQ` keeps matching.
- Alert rules that match a 16.7 text. Match the event name instead:

  | 16.7 text                                                                                                                                                            | 16.8 event name                                                                                                    |
  | -------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------ |
  | `Connection shutdown detected. ...` (Warning)                                                                                                                        | `ConnectionLost` (Warning)                                                                                         |
  | `Failed to create connection (attempt ...). Retrying in ...` (Warning), `Reconnection attempt failed` (Error), `Connection recovery failed. Will retry. ...` (Error) | `ConnectionAttemptFailed` (Warning, or Error when the broker refuses the connection the same way on every attempt) |
  | `Failed to create connection after 5 attempts` (Error)                                                                                                               | `ConnectionFailed` (Error), written only when the start fails                                                      |
  | `Failed to reconnect consumer for queue ...` (Error)                                                                                                                 | `ConsumerAttachFailed` (Warning, or Error when the broker refuses the consumer the same way on every attempt)      |
  | `Connection blocked: ...` (Warning)                                                                                                                                  | `ConnectionBlocked` (Warning)                                                                                      |

- After startup Mocha does not give up on a connection or a consumer, so no entry reports that. To alert on a long outage, use the `Elapsed` property of `ConnectionAttemptFailed` and `ConsumerAttachFailed`. See [What to alert on](../transports/rabbitmq.md#what-to-alert-on).

Every entry carries properties that identify the service, the connection, and the broker in logger scopes. Keep `IncludeScopes = true` in the OpenTelemetry logging configuration to export them.

[Recovery logs](../transports/rabbitmq.md#recovery-logs) lists every entry with its level, text, and event name.

## The receive path logs faults, retries, and redeliveries

The receive pipeline of every transport writes log entries that 16.7 did not write:

| Event name            | Level       | Category                                                             | Written                                                                                  |
| --------------------- | ----------- | -------------------------------------------------------------------- | ---------------------------------------------------------------------------------------- |
| `MessageFaulted`      | Error       | `Mocha.Middlewares.ReceiveFaultMiddleware`                           | Once for every message whose processing failed, with the exception.                      |
| `FaultDelivered`      | Information | `Mocha.Middlewares.ReceiveFaultMiddleware`                           | When the fault was sent to the requester or the message was moved to the error endpoint. |
| `FaultDeliveryFailed` | Error       | `Mocha.Middlewares.ReceiveFaultMiddleware`                           | When that send failed.                                                                   |
| `RetryingMessage`     | Information | `Mocha.ConsumerRetryMiddleware`                                      | For every retry of a handler, with the exception.                                        |
| `RedeliveringMessage` | Warning     | `Mocha.ReceiveRedeliveryMiddleware`                                  | When a redelivery is prepared, with the exception.                                       |
| `MessageRedelivered`  | Information | `Mocha.ReceiveRedeliveryMiddleware`                                  | When the redelivery was dispatched.                                                      |
| `MessageDiscarded`    | Warning     | `Mocha.ConsumerRetryMiddleware`, `Mocha.ReceiveRedeliveryMiddleware` | When an exception policy discards a message.                                             |
| `MessageSkipped`      | Warning     | `Mocha.Middlewares.ReceiveDeadLetterMiddleware`                      | When a message that was not consumed is moved to its skipped or error endpoint.          |

What you will observe:

- The log volume rises with the failure rate. Every faulted message adds one Error entry with its exception.
- Alerts that count Error entries of the application now count faulted messages. Exclude the event name `MessageFaulted`, or set the log level of its category, where that is not wanted.
- Every entry carries `MessageId`, `MessageType`, `CorrelationId`, `ConversationId`, `Endpoint`, and `Transport` in a logger scope.
- Every other entry written while a message is received, including the entries of your handlers, carries the same logger scope.

## Circuit breakers log their state changes

Both circuit breakers of the receive pipeline now log when they open (`CircuitOpen`, Warning, with the last exception), test recovery (`CircuitHalfOpen`, Information), and close (`CircuitClosed`, Information). In 16.7 they logged nothing.

| Circuit breaker | Category                                  | Text starts with                 |
| --------------- | ----------------------------------------- | -------------------------------- |
| Receive-level   | `Mocha.ReceiveCircuitBreakerMiddleware`   | `Consumer circuit for endpoint`  |
| Transport-level | `Mocha.TransportCircuitBreakerMiddleware` | `Transport circuit for endpoint` |

An open circuit pauses the processing of its endpoint. Alert on `CircuitOpen`. See [Configure the circuit breaker](../reliability.md#configure-the-circuit-breaker).

## The receive span carries the conversation ID

The tag `messaging.message.conversation_id` of the receive span now holds the conversation ID of the message. In 16.7 it held the correlation ID. Change trace queries that look up receive spans by correlation ID through this tag. See [How correlation works](../messages.md#how-correlation-works).

# Publish and schedule with SaveChanges

Version 16.8 adds `dbContext.Outbox(bus)`, which writes published and sent messages in the same transaction as the entity changes of the context. Existing `IMessageBus.PublishAsync` calls keep their behavior. See [Publish with SaveChanges](../reliability.md#publish-with-savechanges) and [Schedule with SaveChanges](../scheduling.md#schedule-with-savechanges).

During a rolling upgrade, a 16.7 instance that processes the same outbox table sends a message scheduled through `dbContext.Outbox(bus)` at once, without waiting for its scheduled time. Upgrade every instance that processes the outbox table before you schedule messages through `dbContext.Outbox(bus)`.
