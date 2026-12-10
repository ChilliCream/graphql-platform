---
title: "MULTIPLE_CURSOR_ARGUMENTS"
description: "Composition reports MULTIPLE_CURSOR_ARGUMENTS when an event stream field has more than one argument marked @eventCursor."
---

A subscription field with `@eventStream` can have at most one argument marked with `@eventCursor`. Composition reports this error once for each field with more than one.

# Example

The `after` and the `since` argument of `Subscription.onNotificationReceived` are both marked with `@eventCursor`.

```graphql
# Source schema: Notifications
type Query {
  notificationById(id: ID!): Notification @lookup
}

type Subscription {
  onNotificationReceived(
    after: String @eventCursor
    since: String @eventCursor
  ): NotificationEvent @eventStream(message: "{ notification { id } }")
}

type Notification @key(fields: "id") {
  id: ID!
  text: String!
}

type NotificationEvent {
  notification: Notification!
  cursor: String @eventCursor
}
```

Composition reports:

```text
The @eventStream field 'Subscription.onNotificationReceived' in schema 'Notifications' must not declare more than one @eventCursor argument.
```

# Fix

Keep the marker on `after` and remove it from `since`. Alternatively, remove the argument `since`.

```graphql
# Source schema: Notifications
type Query {
  notificationById(id: ID!): Notification @lookup
}

type Subscription {
  onNotificationReceived(
    after: String @eventCursor
    since: String
  ): NotificationEvent @eventStream(message: "{ notification { id } }")
}

type Notification @key(fields: "id") {
  id: ID!
  text: String!
}

type NotificationEvent {
  notification: Notification!
  cursor: String @eventCursor
}
```

# See also

- [Subscriptions](../subscriptions.md)
