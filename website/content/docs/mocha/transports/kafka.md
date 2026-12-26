---
title: "Kafka Transport"
description: "Publish events with a partition key, consume them in order with a Mocha stream endpoint, and recover a Kafka partition when a record fails."
---

> [!EXPERIMENTAL]
> The Kafka transport is currently in preview and its API may change in future releases.

An order is paid, then shipped. Your handler for the payment needs a retry. If another worker handles the shipment in the meantime, your customer sees a shipped order that still looks unpaid. You want the shipment to wait, but you want to keep processing other orders.

In Kafka, you publish events to a named **topic**, such as `orders`. Kafka appends each event as a **record** to one of the topic's **partitions**. Think of each partition as a separate, ordered list. Use the order ID as the record's **key** so that all events for one order go to the same list.

A Mocha **stream endpoint** processes each partition in the order Kafka stored the records, individually or [in batches](../handlers-and-consumers.md#read-a-kafka-partition-in-batches). While the payment retries, the shipment waits. Other partitions can keep moving. Orders that share the blocked partition have to wait too.

# Publish and consume order events

Start a Kafka broker (a Kafka server) on `localhost:9092` with Docker:

```shell
docker run -d --name mocha-kafka -p 9092:9092 apache/kafka:4.1.0
```

If you already have a broker, use its address in the example below. The app creates a topic named `orders`. Create an empty ASP.NET Core app and install the packages:

```shell
dotnet new web -n Billing
cd Billing
dotnet add package Mocha
dotnet add package Mocha.Hosting
dotnet add package Mocha.Transport.Kafka
```

Replace `Program.cs` with the following code. The app publishes three numbered events for one order. The billing consumer prints the sequence number and the location of each record in Kafka. Each partition numbers its records separately. That number is the record's **offset**.

```csharp filename="Program.cs"
using Mocha;
using Mocha.Hosting;
using Mocha.Transport.Kafka;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddMessageBus()
    .AddMessage<OrderPlaced>(message => message
        .UsePartitionKey<OrderPlaced>(order => order.OrderId.ToString())
        .Publish(route => route.ToKafkaTopic("orders")))
    .AddConsumer<BillingConsumer>()
    .AddKafka(kafka =>
    {
        kafka.BootstrapServers("localhost:9092");
        kafka.DeclareTopic("orders").Partitions(3);
        kafka.Stream("orders", group: "billing")
            .Consumer<BillingConsumer>()
            .StartFrom(StreamPosition.Earliest)
            .OnFailure(failure => failure.DeadLetter());
    });

builder.Services.AddHealthChecks().AddMessageBus();

var app = builder.Build();
app.MapHealthChecks("/health");

app.MapGet("/orders", async (IMessageBus bus, CancellationToken ct) =>
{
    var orderId = Guid.NewGuid();
    for (var sequence = 1; sequence <= 3; sequence++)
    {
        await bus.PublishAsync(new OrderPlaced(orderId, sequence, 49.99m), ct);
    }

    return Results.Ok(new { OrderId = orderId });
});

app.MapGet("/orders/invalid", async (IMessageBus bus, CancellationToken ct) =>
{
    var orderId = Guid.NewGuid();
    await bus.PublishAsync(new OrderPlaced(orderId, 1, 0m), ct);
    return Results.Ok(new { OrderId = orderId });
});

app.Run();

public sealed record OrderPlaced(Guid OrderId, int Sequence, decimal Amount);

public sealed class BillingConsumer : IConsumer<OrderPlaced>
{
    public ValueTask ConsumeAsync(IConsumeContext<OrderPlaced> context)
    {
        var order = context.Message;
        var record = context.Features.Get<StreamRecordFeature>()!;

        if (order.Amount <= 0)
        {
            throw new InvalidOperationException($"Order '{order.OrderId}' has nothing to bill.");
        }

        Console.WriteLine($"Billed event {order.Sequence} of order {order.OrderId} " +
            $"(partition {record.Partition}, offset {record.Offset})");
        return ValueTask.CompletedTask;
    }
}
```

Run the app, then send a request from a second terminal:

```shell
dotnet run --no-launch-profile --urls http://localhost:5000
```

```shell
curl http://localhost:5000/orders
```

Look for three lines like these. The order ID, partition and offsets can differ. All three events should have the same partition and appear in sequence.

```text
Billed event 1 of order 58168d5e-938e-4017-bcb0-817c4e42372f (partition 0, offset 0)
Billed event 2 of order 58168d5e-938e-4017-bcb0-817c4e42372f (partition 0, offset 1)
Billed event 3 of order 58168d5e-938e-4017-bcb0-817c4e42372f (partition 0, offset 2)
```

The publisher waits for Kafka to confirm each record before publishing the next. All three have the same key, so the reader sees them in that order. If two publishers race, the key cannot put events back in business order.

A confirmation means Kafka accepted the record, not that the handler finished. If a publish times out or you cancel it while it is in flight, the record can still reach Kafka. Calling `PublishAsync` again gives the event a new message ID by default. The [inbox](../reliability.md#deduplicate-messages-with-the-transactional-inbox) cannot recognize it as a duplicate. For billing, track the order ID and sequence number to detect a repeated charge.

`UsePartitionKey` selects a string from each message. Mocha sends its UTF-8 bytes as the Kafka record key. A `null` key lets the producer choose any partition. An empty string is a key. The [outbox](../reliability.md#order-messages-across-transactions) and the [scheduler](../scheduling.md) preserve the key, but it does not control the order in which they dispatch messages. Use `UseOutboxOrderingKey` as well when you need the outbox to preserve order across transactions.

> [!WARNING]
> Adding partitions can change which partition a key selects. Records already written stay where they are. A reader can then process a new event for an order before it finishes the old partition. If order matters across the change, pause publishers and let readers finish before adding partitions.

# Share the work or read a second copy

`Stream("orders", group: "billing")` names the topic and a **consumer group**. A group is a set of readers that share the work. Start a second instance with the same group and Kafka divides the partitions between the two. When readers join or leave, Kafka can move partitions between them. This is a **rebalance**.

If an audit service also needs every event, give it a different group, such as `audit`. Reading a record does not remove it. Each group reads at its own pace until Kafka removes old records according to the topic's **retention** settings.

Within an instance, `MaxConcurrency(n)` limits how many partitions of this endpoint can run handlers at once. The default is twice the processor count. With three partitions, at most three readers in a group can do useful work at once, even if you start more instances.

## Choose where to start

A group's **position** is the next offset to read. If `paid` is at offset 8 and `shipped` at 9, finishing `paid` lets Mocha advance to 9. It saves that position to Kafka in an operation called a **commit**.

`StartFrom` is required. It applies only when Kafka has no stored position for that group and partition. Changing it does not rewind a group. To rebuild an order history without disturbing the live reader, start a new group with `Earliest`.

| Start position            | What the group reads                                                                                            |
| ------------------------- | --------------------------------------------------------------------------------------------------------------- |
| `StreamPosition.Earliest` | All records Kafka still has, then new arrivals.                                                                 |
| `StreamPosition.Latest`   | Only records added after the reader establishes its starting position.                                          |
| `StreamPosition.At(time)` | From the first record with a timestamp at or after the given `DateTimeOffset`, or from the end if none matches. |

Kafka forgets an inactive group's positions after seven days by default (`offsets.retention.minutes`). When that happens, `Earliest` can repeat work and `Latest` can miss everything written during the outage.

If you expect to add partitions, use a **fixed** time instead of `Latest`. For example, replace the `Stream` call with this one to read from the beginning of 2026 UTC:

```csharp
kafka.Stream("orders", group: "billing")
    .Consumer<BillingConsumer>()
    .StartFrom(StreamPosition.At(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)))
    .OnFailure(failure => failure.DeadLetter());
```

A reader that sees a new partition added while it runs starts at that partition's first retained record. If the first reader starts **after** the addition, `StartFrom` applies instead. With `Latest`, it skips records written before that first assignment. A fixed time before those records includes them. Do not recalculate it on each restart.

If Kafka forgets the group's position, `At` reads all retained records from that time again, including those you already processed.

## Plan for a record to run again

Mocha commits finished positions every five seconds, when giving up partitions during a rebalance, and at shutdown. A crash after your handler commits its database transaction but before Mocha commits the position can run the handler again. During a handover, two instances can even work on the same record briefly.

Delivery is **at least once**. Use the [transactional inbox](../reliability.md#deduplicate-messages-with-the-transactional-inbox) in the same transaction as your database changes. It prevents a repeated database effect only while it keeps the entry. The inbox distinguishes groups, so a new group can process the same messages. For external effects such as charging a card, pass an idempotency key to the provider.

## Keep the handlers in a group in sync

Register each handler on the bus and bind it explicitly with `Handler<T>()` or `Consumer<T>()` on the stream. You can handle several event types on one stream, but only one handler may match a given message, including through a base type or interface. Configure each topic and group pair once per bus.

Mocha advances past a record when no handler takes its type. During a rolling deployment, an old instance can therefore pass over a new event on behalf of the whole group. Deploy the new handler to **all** group members before publishing that event.

A stream binding only tells Mocha where to read. Use `ToKafkaTopic` to choose where to publish. Without an explicit destination, a matching queue handler can select another transport. Otherwise the default or first transport applies, and Kafka uses the topic name from the message naming convention.

# Decide what happens when a record fails

Suppose the payment handler cannot reach the database. Mocha runs any retries in your [exception policy](../exception-policies.md) in place. If you configure delayed redelivery, Mocha logs a warning at startup and ignores that step on a stream.

A final action applies only to a record that fails on its own. If a [batch still fails after retries](../handlers-and-consumers.md#when-a-batch-fails), Mocha tries its records individually first. The matching rule takes precedence over the endpoint's settings:

- `Discard()` finishes the record without saving a copy.
- `DeadLetter()` writes a copy to an error topic before letting the next record run.

If there is no final action, the stream's `OnFailure` setting applies. The default, `Block()`, keeps trying the same record after pauses of 1, 2, 4, 8, 16 and then 30 seconds. The partition waits, but the pause does not occupy a concurrency slot. A record that Mocha cannot parse or deserialize fails with `UnreadableMessageException` and follows the same failure rules.

The example overrides the default with `OnFailure(failure => failure.DeadLetter())`. Try publishing a record with a zero amount:

```shell
curl http://localhost:5000/orders/invalid
```

Look for an error with the exception and the record's location. For example:

```text
The record of 'orders' partition 0 at offset 0 failed for the group 'billing'. It is dead-lettered.
```

With either `OnFailure` or a policy rule, Mocha logs the error **before** writing the copy. The counter `messaging.stream.dead_lettered.messages` increases when Kafka confirms the write. To inspect the first copy in the example's error topic, run:

```shell
docker exec mocha-kafka /opt/kafka/bin/kafka-console-consumer.sh \
  --bootstrap-server localhost:9092 --topic orders_billing_error \
  --from-beginning --property print.headers=true --max-messages 1
```

Once Kafka confirms the copy, later events run **without** the failed event. After fixing the problem, you can process copies with a separate stream on `orders_billing_error`. Give it its own group, bind the consumer and start at `StreamPosition.Earliest`. The original message still reaches the handler, but it does not regain its place in the original sequence. If the original record had no `x-message-id` header, the copy gets a new message ID. Use the `fault-*` headers for the source partition and offset to identify the original.

If the database goes down, every order might fail. Once `OnFailure` selects 10 records in a row for dead-lettering, Mocha blocks further failures until a handler succeeds. This brake counts records across the endpoint's partitions in one process. Retrying a copy does not count twice. The count starts over on restart.

An explicit policy can still dead-letter a record, and an operator can still release one. These actions, discards and passed-over records leave the count unchanged. If the next record in every partition keeps failing, the entire endpoint stops making progress. Fix the handler or [release a blocked record](#release-one-record-without-restarting). A release does not reset the brake, but a successful handler for a record behind it does.

## Prepare the error topic

The error topic belongs to the group. Its name is `{topic}_{group}_error`, here `orders_billing_error`. The full name must contain 1 to 249 ASCII letters, digits, periods, underscores or hyphens and cannot be `.` or `..`. Keep this limit in mind when naming the group.

Grant the service **Describe** and **Write** on the error topic, plus **Create** if Mocha needs to create it. Set its retention separately to leave enough time to investigate and recover records. See [Configure Kafka](#configure-kafka) for the other permissions.

If `OnFailure` or a policy rule can dead-letter records, startup fails when the name is invalid or the topic is missing and Mocha cannot create it. If only an operator release would need the topic, Mocha logs a warning instead.

By default, Mocha asks Kafka to create the source topics **before** checking the error topics. If the broker is unreachable, that first request times out after about 60 seconds and startup fails.

With `AutoProvision(false)`, Mocha skips the creation request. It checks all error topics in parallel. If the broker does not answer, the check delays startup by up to 10 seconds and Mocha logs a warning. The consumer connects when the broker returns.

Mocha writes directly to Kafka, outside the outbox. The copy has a new timestamp, the original key, value and headers, followed by these headers:

| Headers                                                          | Contents                                                                                                                     |
| ---------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------- |
| `fault-stream`, `fault-group`, `fault-partition`, `fault-offset` | Where the failure happened.                                                                                                  |
| `fault-exception-type`, `fault-timestamp`                        | Exception type and time of the copy attempt. For a released record, this is the release time, not the original failure time. |
| `fault-message`, `fault-stack-trace`                             | Exception details. If the copy is too large, Mocha tries again without these two headers.                                    |

Restrict read access. Exception messages and stack traces can contain sensitive data. A handover after the copy but before the commit can produce a second copy. Use the four source headers to identify duplicates.

If the write fails, the position waits. Mocha retries the copy, not the handler, while this instance owns the partition. After a restart or a handover the handler can run again.

# Recover a blocked partition

To try blocking, replace `.OnFailure(failure => failure.DeadLetter())` with `.OnFailure(failure => failure.Block())`. Add the [C# registration for `Configure<StreamOptions>`](#release-one-record-without-restarting), restart the app and call `/orders/invalid`. Wait for the log to identify the failed record before adding the JSON entry.

**Lag** is the distance between the group's position and the end of a partition. If it grows, check `messaging.stream.partition.blocked`. A value of `1` means a failed record is holding up that partition. The application log names the topic, group, partition and offset and includes the exception.

After more than 60 seconds of blocking, the example's `/health` endpoint returns only `Unhealthy`. Look in the log for details. To include them in the HTTP response, configure a custom `ResponseWriter` in `HealthCheckOptions`.

Use the topic, partition and offset to inspect the original record in your Kafka tools. For example, to read just offset 2 of partition 0 without moving the `billing` group's position:

```shell
docker exec mocha-kafka /opt/kafka/bin/kafka-console-consumer.sh \
  --bootstrap-server localhost:9092 --topic orders \
  --partition 0 --offset 2 --max-messages 1 --property print.headers=true
```

If a dependency is down, restore it and let the next attempt run. If the handler has a bug, deploy a fix. If this particular record cannot succeed and later records can safely run without it, release it to the error topic.

> [!WARNING]
> Kafka retention continues while a partition is blocked. If the outage lasts longer than the topic keeps its records, the group can lose data. When its position falls below the first available offset, Mocha logs the gap and continues at the first available record.

## Release one record without restarting

Before you need a release, add this registration after `WebApplication.CreateBuilder(args)` in the example:

```csharp
builder.Services.Configure<StreamOptions>(
    builder.Configuration.GetSection("Mocha:Streams"));
```

Check that the error topic name is valid and the topic exists or can be created. An invalid name makes Mocha ignore releases. If the copy cannot be written, the partition stays blocked.

You can merge the following section into the JSON configuration of every instance. Only the instance that owns the partition acts on it, and ownership can change during a rebalance. Use the coordinates from the log and write both the partition and the offset as strings. The default ASP.NET Core JSON provider reloads changes while the app runs. If you use a different provider, make sure it supports reloads.

```json
{
  "Mocha": {
    "Streams": {
      "ReleasedRecords": [
        {
          "Stream": "orders",
          "Group": "billing",
          "Partition": "0",
          "Offset": "2"
        }
      ]
    }
  }
}
```

During a retry pause, the change triggers the copy immediately, without another handler attempt. If the record is still running or has not yet run, Mocha copies it only if it fails. Look for the release warning, then check that `messaging.stream.dead_lettered.messages` increases and the partition advances. You can leave the entry in place after use. Removing it does not cancel a copy already in progress.

## Recover a position beyond the end

If the group's position is **beyond** the end of a partition, Mocha stops reading it and reports it as unhealthy. The running reader does not recover on its own.

If someone deleted and recreated the topic, do not just restart the group. Kafka removes the group's stored positions, but a reader that is still running can store its old position again. Once the new topic grows past that position, the group skips the records before it **without an error**. Stop **all** instances, then reset every partition with the command below, using `--topic orders` instead of `--topic orders:0`.

If you recreate a topic on purpose, stop the group first. `StartFrom` then applies to the new topic, and `Latest` skips records written before the group starts again.

If the topic was not recreated and the stored position is too high, a restart alone does not help either. Stop **all** instances of the group first, because Kafka refuses a reset while the group is active. For example, preview a reset of just partition 0 of `orders` to its first retained record:

```shell
docker exec mocha-kafka /opt/kafka/bin/kafka-consumer-groups.sh \
  --bootstrap-server localhost:9092 --group billing --topic orders:0 \
  --reset-offsets --to-earliest --dry-run
```

Check the proposed offset. This reset can repeat work. To apply it, run the same command with `--execute` instead of `--dry-run`, then start the group again.

# Read records from other producers

If another service already writes orders to Kafka as JSON, you can read them without asking the producer to add Mocha headers. Tell the billing stream what a record means when it names no message type:

```csharp
kafka.Stream("orders", group: "billing")
    .DefaultMessageType<OrderPlaced>()
    .Consumer<BillingConsumer>()
    .StartFrom(StreamPosition.Earliest);
```

Mocha looks up `x-message-type` first, then tries the names in `x-enclosed-message-types`, a JSON array of strings. It uses the default only when neither header names a type. Missing or null headers and empty names do not count.

If the record names types but **none is known**, Mocha passes it over and counts it rather than reading it as an order. It might be a new event that an older instance cannot handle yet. Without a default, Mocha also passes over unnamed records.

The stream must have a handler or consumer for the default type or its [tombstone](#handle-deletions), or startup fails. If you [read copies from the error topic](#prepare-the-error-topic), set the same default on that stream. The copy still has the original headers.

## Match the record format

For the `OrderPlaced` record in `Program.cs`, the key and value below are UTF-8 text. With the default type above, the producer can omit both headers:

| Part of the Kafka record  | Example                                                                          |
| ------------------------- | -------------------------------------------------------------------------------- |
| Key                       | `58168d5e-938e-4017-bcb0-817c4e42372f`                                           |
| Value                     | `{"OrderId":"58168d5e-938e-4017-bcb0-817c4e42372f","Sequence":1,"Amount":49.99}` |
| Optional `x-message-type` | `urn:message:global:order-placed`                                                |
| Optional `x-content-type` | `application/json`                                                               |

Without `x-content-type`, Mocha uses the first content type configured on the message type, the transport or the bus, in that order. This defaults to JSON, even when the record names its type. A body that cannot be deserialized fails with `UnreadableMessageException` and follows the stream's [failure policy](#decide-what-happens-when-a-record-fails).

Match the JSON property names **including case**. With Mocha's default serializer, `"amount": 5` does not set `Amount`. A missing or differently cased property silently gets its default value, so the example consumer receives `0` and rejects the order.

If your producer uses `amount`, map that name with `[property: JsonPropertyName("amount")]` on the positional record parameter. The attribute applies to every record of this type, including those Mocha publishes. Records that still contain `Amount` then get the default value, so do not add it to a type that is already in use.

To reject a missing property during deserialization, use a `required` property or mark the parameter with `[property: JsonRequired]`. Mocha then reports `UnreadableMessageException` instead of calling the handler. Both attributes are in `System.Text.Json.Serialization`.

When the producer supplies a type name, use the receiving service's exact [message identity](../messages.md#how-message-type-resolution-works). Moving `OrderPlaced` into a namespace changes its default identity. To check the contract, inspect a record published by Mocha. Use the same key bytes and partitioning algorithm on all producers. Mocha uses `murmur2_random`, which matches the default Java producer for non-null keys.

## Read envelope metadata

The producer can supply additional information in these headers:

| Headers                                                                              | Format                                                                                                                                       |
| ------------------------------------------------------------------------------------ | -------------------------------------------------------------------------------------------------------------------------------------------- |
| `x-message-id`                                                                       | A stable ID for the event. If omitted, Mocha uses `{topic}/{partition}/{offset}`.                                                            |
| `x-correlation-id`, `x-conversation-id`, `x-causation-id`                            | IDs that relate messages to one another.                                                                                                     |
| `x-sent-at`, `x-deliver-by`                                                          | Unix time in milliseconds. Without `x-sent-at`, Mocha uses the record timestamp when available. An expired message does not run the handler. |
| `x-source-address`, `x-destination-address`, `x-response-address`, `x-fault-address` | Mocha addresses. A response address does not enable Kafka replies.                                                                           |

Custom headers arrive as text, even for numbers and booleans. A decimal header can lose digits when the outbox or scheduler stores it as a floating-point number. Send a string when every digit matters.

The example uses `IConsumer<OrderPlaced>` because an `IEventHandler<OrderPlaced>` does not receive the consume context. Inside `ConsumeAsync`, read `context.Features.Get<StreamRecordFeature>()`. It gives you `Stream`, `Group`, `Partition`, `Offset`, `Timestamp` and the original `Key` bytes. The key is not repeated in a `partition-key` header.

# Handle deletions

Suppose your service keeps a local copy of each customer. A producer writes customer updates to `customers`, using the customer ID as the key. On a **compacted** topic, Kafka periodically removes older records for each key and keeps the latest one. When the producer deletes a customer, your service needs to know which entry to remove from its own copy.

The producer marks the deletion with a **tombstone**: a record with the customer's key and a null value. An empty value (zero bytes) is not a tombstone.

```csharp
await bus.PublishAsync(new Tombstone<Customer>("customer-42"), cancellationToken);
```

`Key` is the partition key. Use the same string you return from `UsePartitionKey<Customer>` so updates and deletions go to the same partition. Mocha sends the key as UTF-8 and names `Customer` in the headers, not `Tombstone<Customer>`.

## Remove the local copy

Keep the copy in a database shared by all instances in the group. Each instance reads only its assigned partitions, and after a restart the group resumes at its stored positions. This EF Core handler deletes the customer row. If the row is already gone, the delete does nothing:

```csharp
using Microsoft.EntityFrameworkCore;
using Mocha;

public sealed record Customer(string Id, string Name);

public sealed class CustomerDeletedHandler(AppDbContext dbContext)
    : IEventHandler<Tombstone<Customer>>
{
    public async ValueTask HandleAsync(
        Tombstone<Customer> message,
        CancellationToken cancellationToken)
    {
        await dbContext.Customers
            .Where(customer => customer.Id == message.Key)
            .ExecuteDeleteAsync(cancellationToken);
    }
}
```

Register `CustomerDeletedHandler` with `AddEventHandler<CustomerDeletedHandler>()` and bind it on the same stream as the handler that writes customer updates. With `Customer` as the default type, both handlers can read records from a producer that sends no headers:

```csharp
kafka.Stream("customers", group: "directory")
    .DefaultMessageType<Customer>()
    .Handler<CustomerUpdatedHandler>()
    .Handler<CustomerDeletedHandler>()
    .StartFrom(StreamPosition.Earliest);
```

The null value selects the deletion handler. Mocha passes over and counts a null value if the key is missing, the type is unknown or the stream has no matching tombstone handler. If a handler takes the tombstone but the key is not valid UTF-8, the record fails with `UnreadableMessageException`. The stream's [failure policy](#decide-what-happens-when-a-record-fails) applies and blocks the partition by default.

Kafka removes tombstones too, so a slow group can miss deletions. Set `delete.retention.ms` (24 hours by default) longer than the longest delay you expect, including the time a new group needs to read the topic from the start.

## Route a deletion to Kafka

By default a tombstone goes where `Customer` goes. If that destination is a queue, publishing throws `NotSupportedException`: a queue has no key to delete. Give the tombstone its own Kafka destination in `AddMessageBus()`. Publish and send use separate routes, so configure both if you use both:

```csharp
builder.Services
    .AddMessageBus()
    .AddMessage<Tombstone<Customer>>(message => message
        .Publish(route => route.ToKafkaTopic("customers"))
        .Send(route => route.ToKafkaTopic("customers")))
    .AddKafka(kafka => kafka.BootstrapServers("localhost:9092"));
```

You can schedule a tombstone or publish it through the outbox. By default, the outbox preserves order only within a transaction. To keep a deletion behind an update from an earlier transaction, give both types the same [outbox ordering key](../reliability.md#order-messages-across-transactions): `UseOutboxOrderingKey<Customer>(c => $"customer:{c.Id}")` and `UseOutboxOrderingKey<Tombstone<Customer>>(t => $"customer:{t.Key}")`.

## Check handler registration

Bind the tombstone handler to a stream. If it binds to a queue, the app fails at startup.

Registering a handler for `Tombstone<Customer>` anywhere on the bus also makes `Customer` a known message type. Suppose `Customer` implements two interfaces and one stream has a handler for each. Both would take the same customer update. Startup fails and names those two handlers, not the new tombstone handler. Move one of the two to a separate stream endpoint with its own group.

The [source generator](../handler-registration.md) registers the tombstone serializer, including for Native AOT. You do not need `Tombstone<Customer>` in your `JsonSerializerContext`. In AOT mode without the generator, register `Customer` with its enclosed types or startup fails. Only a stream handler that takes the tombstone needs `AddSerializer(new TombstoneSerializer<Customer>())` inside `AddMessage<Tombstone<Customer>>()`. Publishing alone does not require the serializer.

# Run the service in production

## Configure Kafka

`BootstrapServers` takes a comma-separated list of broker addresses. By default Mocha asks Kafka to create topics with the broker's partition count and replication factor. Use `DeclareTopic` to set `Partitions` or `ReplicationFactor` for a new topic. Mocha never changes an existing topic.

With automatic provisioning enabled, the service needs **Create** for the topics it asks Kafka to create, **even if they already exist**. Without it, startup fails. If your team manages topics separately, create the source, destination and error topics in advance and call `kafka.AutoProvision(false)`.

Grant the service these [Kafka permissions](https://kafka.apache.org/41/security/authorization-and-acls/) for the work it does:

| Resource                                              | Permissions                |
| ----------------------------------------------------- | -------------------------- |
| Each topic the service reads                          | **Read** and **Describe**  |
| Each consumer group it joins                          | **Read**                   |
| Each topic it publishes to, including the error topic | **Write** and **Describe** |

Use `ConfigureProducer` and `ConfigureConsumer` for client settings such as authentication. Changing a setting in this table causes startup to fail:

| Client   | Settings controlled by Mocha                                                                                                                                                                                                                        |
| -------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Producer | `enable.idempotence=true`, `acks=all`, `partitioner=murmur2_random`, `dotnet.producer.enable.background.poll=true`, `dotnet.producer.enable.delivery.reports=true`. Leave `transactional.id` unset.                                                 |
| Consumer | `enable.auto.commit=false`, `enable.auto.offset.store=false`, `auto.offset.reset=error`, `enable.partition.eof=true`, `partition.assignment.strategy=cooperative-sticky`, `group.protocol=classic`. Set the group through `Stream`, not `group.id`. |

Keep `check.crcs` enabled, its default in Mocha. If a checksum fails, the Kafka client reports a read error. Mocha retries the read and reports the partition as unhealthy. Unlike a malformed JSON value, a record the client cannot read cannot be copied to the error topic. Turning off the check can let damaged data reach the handler or stop the reader without an error.

## Set up health checks and alerts

The example uses `Mocha.Hosting` to expose `/health`. On a Kafka-only bus, register `AddMessageBus()` on the ASP.NET Core health checks. Do **not** call `AddHealthCheck()` on the bus builder. Without a reply endpoint or an explicit health request destination, the check uses the transport reports alone. If you register the request handler by mistake, startup fails with this message:

```text
The request handler 'HealthRequestHandler' cannot consume a stream. A request handler needs a transport with queues.
```

An instance can be healthy without owning a partition, for example when the group has more instances than partitions. If that instance encounters a group error, it stays unhealthy until the next rebalance, even if the other instances keep processing records.

By default a single record blocked for more than 60 seconds makes the check `Unhealthy`. If you use it for readiness, that can take the entire instance out of traffic. Use a separate probe or report `Degraded` for bus failures. Add this import to `Program.cs` and replace the existing health check registration:

```csharp
using Microsoft.Extensions.Diagnostics.HealthChecks;

builder.Services.AddHealthChecks()
    .AddMessageBus(failureStatus: HealthStatus.Degraded);
```

The [health check](../hosting.md#health-checks) reports a failed dead-letter write as soon as the producer reports the failure. During a broker outage, this can take `message.timeout.ms` (five minutes by default). A handler that never returns has not failed, so the check does not flag it just for running too long. Alert on `messaging.stream.oldest_unfinished.age` as well. It measures time since the record's timestamp, not time inside the handler. See [stream metrics](../observability.md#monitor-stream-endpoints) for the full list.

## Allow time to stop

On shutdown, allow up to 20 seconds for running handlers, 5 seconds for the final commit and 5 seconds to leave the group. That can use the entire 30-second default shutdown timeout of the .NET host. Set `HostOptions.ShutdownTimeout` and the deployment's termination grace period long enough for the rest of the service to stop too. Honor the handler's cancellation token. Work that did not make the last commit can run again.

## When to use a queue instead

Use a queue transport alongside Kafka for request/reply, request handlers with or without a response, sagas or delayed redelivery. A request to Kafka fails immediately. For [scheduled publishing](../scheduling.md), configure `UsePostgresScheduling()`. The Kafka transport does not support Kafka transactions or a schema registry.

# Next steps

- [Transports](./index.md) - Combine a Kafka stream with queue endpoints on the same bus.
- [Reliability](../reliability.md) - Set up the transactional inbox and outbox.
- [Observability](../observability.md) - Trace a record and monitor the progress of each partition.

> **Runnable example:** [Kafka](https://github.com/ChilliCream/graphql-platform/tree/main/src/Mocha/src/Examples/Transports/Kafka)
