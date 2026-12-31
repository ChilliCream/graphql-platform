---
title: Migrate Hot Chocolate Fusion from 16 to 17
description: "Migration guide for upgrading Hot Chocolate Fusion from version 16 to 17."
---

Apply the [changes in the 16.8 patch releases](./migrate-from-16-7-to-16-8.md#changes-in-patch-releases) first, if the application does not run the latest 16.8 patch yet.

Update every Hot Chocolate Fusion package in the application to version 17 before applying these changes.

# Breaking changes

## Supported target frameworks

Support for .NET 8 and .NET 9 has been removed. Hot Chocolate Fusion 17 targets .NET 10 and .NET 11, so update the gateway and every source schema project that references a Hot Chocolate Fusion package to `net10.0` or later.

## ISourceSchemaClient.SubscribeAsync removed

`ISourceSchemaClient.SubscribeAsync` is removed, and `StartSubscriptionAsync` replaces it. A custom source schema client implements `StartSubscriptionAsync`, which has no default implementation. It completes once the subscription is established and returns an `ISourceSchemaSubscription`, and it throws when the subscription cannot be established. A `GraphQLException` that carries errors becomes a request error with those errors, see [A subscription that cannot start returns a request error](#a-subscription-that-cannot-start-returns-a-request-error).

```csharp
public async ValueTask<ISourceSchemaSubscription> StartSubscriptionAsync(
    OperationPlanContext context,
    SourceSchemaClientRequest request,
    CancellationToken cancellationToken)
{
    var response = await SendSubscriptionRequestAsync(request, cancellationToken);

    return new MySourceSchemaSubscription(response);
}
```

The returned subscription owns what the start opened until it is disposed, and `ReadEventsAsync` yields the events of the subscription. The `cancellationToken` cancels the start and has no effect once the subscription is started.

`HttpSourceSchemaClient` and `InMemorySourceSchemaClient` have no `SubscribeAsync` member either. Code that called it calls `StartSubscriptionAsync` and reads the events with `ReadEventsAsync`.

## IEventStreamBroker.SubscribeAsync removed

`IEventStreamBroker.SubscribeAsync` is removed, and `StartSubscriptionAsync` replaces it. A custom event stream broker implements `StartSubscriptionAsync`, which has no default implementation. It completes once the subscription is established and returns an `IEventStreamSubscription`, and it throws when the subscription cannot be established. A `GraphQLException` that carries errors becomes a request error with those errors, see [A subscription that cannot start returns a request error](#a-subscription-that-cannot-start-returns-a-request-error).

```csharp
public async ValueTask<IEventStreamSubscription> StartSubscriptionAsync(
    ISubscriptionFieldContext context,
    string[] topics,
    string? cursor,
    CancellationToken cancellationToken)
{
    var connection = await ConnectAsync(topics, cursor, cancellationToken);

    return new MyEventStreamSubscription(connection);
}
```

A start that fails releases what it created before it throws. The `cancellationToken` cancels the start and has no effect once the subscription is started. A started subscription owns its resources until it is disposed, and `ReadEventsAsync` yields the messages of the subscription. The caller owns each yielded `EventMessage` and disposes it after consuming it.

The built-in brokers have no `SubscribeAsync` member either. Code that called it on a broker created through `IEventStreamBrokerFactory` calls `StartSubscriptionAsync` and reads the messages with `ReadEventsAsync`.

# Behavioral breaking changes

## A subscription that cannot start returns a request error

The gateway answers a subscription once the subgraph or the broker has accepted it, and a subscription that cannot start returns a request error: a result with `errors`, without `data`, and without a stream. In version 16, the gateway opened the response stream before it contacted the subgraph or the broker, so a failed start reached the GraphQL client as the first event of the stream. A cursor that the broker cannot honor shows the change. In version 16 the first event was:

```json
{
  "errors": [
    {
      "message": "The cursor is invalid.",
      "path": ["onProductPriceChanged"]
    }
  ],
  "data": { "onProductPriceChanged": null }
}
```

In version 17 the result is:

```json
{
  "errors": [
    {
      "message": "The cursor is invalid."
    }
  ]
}
```

Over SSE the result is one `next` event followed by `complete`, over WebSockets it is an `error` message, and a GraphQL client that accepts `application/graphql-response+json` receives a response with status 400. The errors of a failed start carry no `path` and no `locations`. A subgraph's errors keep their message and extensions, and the gateway adds no error of its own to them.

When a subgraph sends its rejection as an event of its stream, the gateway ends the GraphQL client's stream with a last result that carries only the subgraph's errors.

Update GraphQL clients that look for a failed start in the first event of a subscription to handle a request error. [When a subscription cannot start](../subscriptions.md#when-a-subscription-cannot-start) describes what a GraphQL client receives.

## Subscription requests accept application/graphql-response+json

The `Accept` header that the gateway sends to a subgraph for a subscription always ends with `application/graphql-response+json`, unless the configured `formats` already list it. The default header is `application/jsonl, text/event-stream, application/graphql-response+json`. A subgraph that serves the media type answers a rejected subscription with a GraphQL response instead of a stream, and the gateway returns the subgraph's errors to the GraphQL client. A subgraph that does not serve the media type sends its rejection as an event of its stream.

## Kafka and Azure Event Hubs bound the start with their seeding timeouts

The Kafka `SeedingDeadline` (default 5 s) bounds the check of the subscribed topics that starts every Kafka subscription. A topic that does not exist yet counts as started, and the subscription waits for it. An unreachable cluster, an authorization error, or an expired deadline fails the start. In version 16, an unreachable cluster did not fail the subscription, because the consumer retried without reporting an error.

The Azure Event Hubs `SeedingQueryTimeout` (default 2 s) bounds the partition lookup that starts a subscription without a cursor, in addition to the lookups of a cursor-enabled subscription. An unreachable or missing hub, or an expired timeout, fails the start.

Raise `SeedingDeadline` for Kafka or `SeedingQueryTimeout` for Azure Event Hubs if a subscription fails to start against a slow cluster or namespace.

## Amazon SQS bounds the deletion of subscription resources

`AmazonSqsEventStreamOptions.TeardownTimeout` bounds how long the broker waits to delete a subscription's queue and SNS subscriptions when the subscription ends or fails to start. The default is 10 seconds. `Timeout.InfiniteTimeSpan` waits without a bound, and every other value must be greater than zero. In version 16, the broker waited for the deletion without a bound.

```csharp
builder
    .AddGraphQLGateway()
    .AddAmazonSqsEventStreamBroker(options =>
    {
        options.TeardownTimeout = Timeout.InfiniteTimeSpan;
    });
```
