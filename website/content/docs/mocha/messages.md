---
title: "Messages"
description: "Understand the message envelope, naming conventions, correlation, and message type identity in Mocha, and learn how to define message types."
---

A message is any C# class, record, or struct. No base class, no marker interface, no framework attributes. You define a type that holds your business data, and Mocha handles everything else - routing, serialization, correlation, and delivery. Records are used throughout the examples because they naturally fit message semantics, but they are not required. Mocha serializes message bodies as JSON by default.

# Why envelopes exist

When a message crosses a process boundary, it carries more than your business payload. The receiving service needs to know what type the message is, where it came from, when it was sent, and how it relates to other messages in a workflow. None of this belongs in your domain model.

Mocha solves this with the **envelope pattern**: every message is wrapped in an envelope containing headers and the serialized body. Your POCO contains business data; the envelope contains infrastructure metadata. Keep them separate.

This separation means your `OrderPlaced` record stays a clean contract with business properties. The envelope wraps it with everything the infrastructure needs: correlation identifiers, addressing, timestamps, and custom headers. The bus builds the envelope automatically when you publish or send - most of the time you never interact with it directly.

# Naming conventions

> **Convention:** Name commands in imperative verb-noun form (`PlaceOrder`, `ProcessPayment`). Name events in past-tense noun-verb form (`OrderPlaced`, `PaymentProcessed`). The name communicates intent - commands request action, events announce what happened.

Following this convention makes the intent of each message type clear at a glance and keeps your codebase consistent with the broader .NET messaging ecosystem.

# Define and use messages

This section walks through defining a message, attaching custom headers when publishing, and reading envelope metadata inside a handler.

## Define a message

Messages can be any class, record, or struct. Records with `{ get; init; }` properties are a natural fit:

```csharp filename="OrderPlaced.cs"
namespace MyApp;

public sealed record OrderPlaced
{
    public required Guid OrderId { get; init; }
    public required string CustomerId { get; init; }
    public required decimal TotalAmount { get; init; }
}
```

The record holds business data only. No framework types, no base classes, no marker interfaces.

## Choose a partition key

When events for one order must stay in sequence, use `UsePartitionKey<OrderPlaced>(order => order.OrderId.ToString())` on the message descriptor in `AddMessage<OrderPlaced>()`. The [Kafka transport](./transports/kafka.md#publish-and-consume-order-events) sends the UTF-8 bytes of the resulting string as the record key. A `null` result leaves the partition open to the producer's choice. An empty string is a key.

## Publish with custom headers

To attach custom metadata, pass `PublishOptions` with a `Headers` dictionary:

```csharp
await bus.PublishAsync(
    new OrderPlaced
    {
        OrderId = Guid.NewGuid(),
        CustomerId = "CUST-001",
        TotalAmount = 99.95m
    },
    new PublishOptions
    {
        Headers = new() { ["x-tenant"] = "acme", ["x-trace-id"] = "abc-123" }
    },
    CancellationToken.None);
```

For commands, use `SendOptions` with the same `Headers` property:

```csharp
await bus.SendAsync(
    new ProcessPayment { OrderId = "ORD-1", Amount = 99.95m },
    new SendOptions
    {
        Headers = new() { ["x-tenant"] = "acme" }
    },
    CancellationToken.None);
```

The bus merges your headers into the envelope's header collection before dispatching.

## Message headers

A header value must map to one of these portable representations: `null`, a boolean, a string, a
number, an object with string keys, or an array. You can set headers with the following CLR values;
Mocha converts them as shown:

| Value supplied                                                         | Header value                                         |
| ---------------------------------------------------------------------- | ---------------------------------------------------- |
| `null`, `bool`, `string`                                               | `null`, boolean, or string                           |
| `sbyte`, `byte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`     | integer number                                       |
| `float`, `double`, `decimal`                                           | number                                               |
| `char`                                                                 | one-character string                                 |
| `Guid`                                                                 | GUID string                                          |
| `Uri`                                                                  | original URI string                                  |
| an enum                                                                | member name                                          |
| `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`                   | ISO 8601 string                                      |
| `TimeSpan`                                                             | constant-format (`c`) string                         |
| `byte[]`, `ArraySegment<byte>`, `ReadOnlyMemory<byte>`, `Memory<byte>` | base64 string                                        |
| a JSON scalar                                                          | the corresponding `null`, boolean, string, or number |
| a JSON object, nested headers, or a dictionary with string keys        | object whose values are mapped recursively           |
| a JSON array or sequence                                               | array whose values are mapped recursively            |

Dictionary keys must be strings, and every value in a dictionary or sequence must itself be a
supported header value. Use a string when the exact text representation matters, such as for a
high-precision decimal or an application-specific identifier. Other CLR types are not supported as
header values.

## Access envelope metadata in a handler

`IEventHandler<T>` receives the deserialized message and a cancellation token - that is all. To read message IDs, correlation IDs, timestamps, or custom headers, implement `IConsumer<T>` instead. The `IConsumeContext<T>` parameter gives you both the deserialized message and all envelope fields:

```csharp filename="OrderAuditConsumer.cs"
using Mocha;

namespace MyApp;

public class OrderAuditConsumer(ILogger<OrderAuditConsumer> logger)
    : IConsumer<OrderPlaced>
{
    public ValueTask ConsumeAsync(
        IConsumeContext<OrderPlaced> context,
        CancellationToken cancellationToken)
    {
        // The deserialized message
        var order = context.Message;

        // Envelope metadata - generated by the bus automatically
        logger.LogInformation(
            "MessageId={MessageId} CorrelationId={CorrelationId} " +
            "ConversationId={ConversationId} SentAt={SentAt}",
            context.MessageId,
            context.CorrelationId,
            context.ConversationId,
            context.SentAt);

        // Custom headers you attached when publishing
        if (context.Headers.TryGetValue("x-tenant", out var tenant))
        {
            logger.LogInformation("Tenant: {Tenant}", tenant);
        }

        return default;
    }
}
```

Register a consumer with `.AddConsumer<T>()`:

```csharp
builder.Services
    .AddMessageBus()
    .AddConsumer<OrderAuditConsumer>()
    .AddInMemory();
```

When the handler processes a published `OrderPlaced` event, you see output like:

```text
MessageId=3f2a... CorrelationId=7b1c... ConversationId=9d4e... SentAt=2026-02-25T10:30:00Z
Tenant: acme
```

The bus generates `MessageId`, `CorrelationId`, and `ConversationId` automatically. Your custom headers appear alongside them.

> [!TIP]
> Use `IEventHandler<T>` when you only need the message payload. Switch to `IConsumer<T>` when you need envelope metadata or custom headers. Both can coexist for the same message type - Mocha routes to all registered handlers and consumers.

# How correlation works

Mocha uses three identifiers to track relationships between messages:

```text
ConversationId ─── groups all messages in a logical conversation
  │
  ├── CorrelationId ─── chains messages in a specific workflow
  │     │
  │     ├── CausationId ─── links parent → child
  │     │     │
  │     │     └── CausationId ─── links parent → child
  │     │
  │     └── CausationId ─── links parent → child
  │
  └── CorrelationId ─── a different workflow in the same conversation
```

**ConversationId** is the broadest scope. When you publish the first message in a flow, the bus generates a `ConversationId`. Every subsequent message in that conversation - across services, across handler chains - inherits the same `ConversationId`. Use it to find all messages that belong to a single business transaction.

**CorrelationId** is narrower. It groups messages within a specific workflow or saga instance. A single conversation may contain multiple correlation scopes - for example, an order saga and a payment saga both triggered by the same initial event.

**CausationId** traces direct causality. When a handler publishes or sends a new message in response to a received message, the bus sets the new message's `CausationId` to the `MessageId` of the received message. This creates a parent-child chain you can follow to reconstruct the exact sequence of events.

Together, these three identifiers give you full traceability without adding any fields to your message records.

# How message type resolution works

When you register a message type - explicitly with `AddMessage<T>()` or implicitly by adding a handler - Mocha assigns it a URN-based identity:

```text
urn:message:<namespace>:<type-name>
```

For example, `MyApp.Contracts.OrderPlaced` becomes:

```text
urn:message:my-app.contracts:order-placed
```

The bus stores this identity in the `MessageType` field of the envelope. On the receiving side, the message type selection middleware matches the incoming URN against the registered types to find the correct CLR type for deserialization.

Use `AddMessage<T>()` to configure a message type explicitly - for example, to pin its URN when refactoring CLR namespaces, or to configure a send route:

```csharp
builder.Services
    .AddMessageBus()
    .AddMessage<OrderPlaced>(d =>
    {
        d.Send(route => route.ToQueue("orders-queue"));
    })
    .AddInMemory();
```

To set the identity of all your message types in one place, register a message type convention with `AddConvention`. Your conventions run before the convention that assigns the URN, so a type keeps the URN only when your convention leaves its `Identity` unset. Conventions also run after the configuration from `AddMessage<T>()`, so check for a null `Identity` to keep identities set there.

```csharp
public sealed class FullNameIdentityConvention : IMessageTypeConfigurationConvention
{
    public void Configure(IMessagingConfigurationContext context, MessageTypeConfiguration configuration)
    {
        if (configuration is { Identity: null, RuntimeType: { } type }
            && type.Assembly != typeof(IMessageBus).Assembly)
        {
            configuration.Identity = type.FullName;
        }
    }
}

builder.Services
    .AddMessageBus()
    .AddConvention(new FullNameIdentityConvention())
    .AddInMemory();
```

The assembly check keeps the URNs of Mocha's own message types, such as acknowledgements and saga timeouts. Every service that exchanges a message must assign it the same identity.

**Polymorphic messages.** If a message class implements interfaces or extends base classes that are also registered as message types, the envelope carries all of those identities in the `EnclosedMessageTypes` array. This allows a handler registered for an interface to receive messages that implement it.

# Message versioning

Evolving message contracts requires care because producers and consumers may deploy independently. Adding a new `init` property with a default value is backward-compatible - existing consumers that do not know about the property ignore it during deserialization. Renaming or removing a required property is breaking and requires a coordinated deployment or a versioning strategy.

When you need to refactor a message type's CLR namespace without changing its wire identity, use `AddMessage<T>()` to pin the URN explicitly. This decouples the type's wire identity from its CLR location, so consumers continue to receive the message under the old URN even after you move or rename the class.

# Next steps

Now that you understand message structure, learn the three messaging patterns.

- [**Messaging Patterns**](./messaging-patterns.md) - Pub/sub events, point-to-point commands, and request/reply.

> **Full demo:** [Demo.Contracts](https://github.com/ChilliCream/graphql-platform/tree/main/src/Mocha/examples/Demo/Demo.Contracts) contains a complete set of message contracts for an e-commerce system - events (`OrderPlacedEvent`, `PaymentCompletedEvent`), send messages (`ProcessRefundCommand`, `ReserveInventoryCommand`), and request/reply pairs used by sagas.
