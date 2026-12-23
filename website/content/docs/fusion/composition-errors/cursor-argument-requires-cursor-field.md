---
title: "CURSOR_ARGUMENT_REQUIRES_CURSOR_FIELD"
description: "Composition reports CURSOR_ARGUMENT_REQUIRES_CURSOR_FIELD when an event stream field has an @eventCursor argument and its return type has no @eventCursor field."
---

A subscription field with `@eventStream` and an argument marked with `@eventCursor` needs a field marked with `@eventCursor` on its return type. Composition reports this error when the return type has no such field, and when the return type is not an object or interface type.

# Example

The `after` argument of `Subscription.onNotificationReceived` is marked with `@eventCursor`, but `NotificationEvent` has no field with that marker.

```graphql
# Source schema: Notifications
type Query {
  notificationById(id: ID!): Notification @lookup
}

type Subscription {
  onNotificationReceived(after: String @eventCursor): NotificationEvent
    @eventStream(message: "{ notification { id } }")
}

type Notification @key(fields: "id") {
  id: ID!
  text: String!
}

type NotificationEvent {
  notification: Notification!
}
```

Composition reports:

```text
The @eventCursor argument on field 'Subscription.onNotificationReceived' in schema 'Notifications' requires an @eventCursor field on the event payload type.
```

# Fix

Add a `String` field marked with `@eventCursor` to `NotificationEvent`. Alternatively, remove the `@eventCursor` marker from the argument.

```graphql
# Source schema: Notifications
type Query {
  notificationById(id: ID!): Notification @lookup
}

type Subscription {
  onNotificationReceived(after: String @eventCursor): NotificationEvent
    @eventStream(message: "{ notification { id } }")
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
