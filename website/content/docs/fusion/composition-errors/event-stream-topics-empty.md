---
title: "EVENT_STREAM_TOPICS_EMPTY"
description: "Composition reports EVENT_STREAM_TOPICS_EMPTY when the topics argument of an @eventStream directive is an empty list."
---

The `topics` argument of `@eventStream` is optional. When it is set, it must contain at least one topic. Composition reports this error for each directive with `topics: []`.

# Example

The `Subscription.onNotificationReceived` field of the Notifications source schema sets `topics` to an empty list.

```graphql
# Source schema: Notifications
type Query {
  notificationById(id: ID!): Notification @lookup
}

type Subscription {
  onNotificationReceived(userId: ID!): Notification
    @eventStream(topics: [], message: "{ id }")
}

type Notification @key(fields: "id") {
  id: ID!
  text: String!
}
```

Composition reports:

```text
The @eventStream directive on field 'Subscription.onNotificationReceived' in schema 'Notifications' must not declare an empty list of topics. Omit the 'topics' argument to derive topics automatically.
```

# Fix

Omit the `topics` argument. Composition then derives the topic from the name of the field and its arguments. Alternatively, list at least one topic, for example `topics: ["notifications-{$args.userId}"]`.

```graphql
# Source schema: Notifications
type Query {
  notificationById(id: ID!): Notification @lookup
}

type Subscription {
  onNotificationReceived(userId: ID!): Notification
    @eventStream(message: "{ id }")
}

type Notification @key(fields: "id") {
  id: ID!
  text: String!
}
```

# See also

- [Subscriptions](../subscriptions.md)
