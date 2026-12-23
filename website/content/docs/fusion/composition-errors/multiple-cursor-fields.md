---
title: "MULTIPLE_CURSOR_FIELDS"
description: "Composition reports MULTIPLE_CURSOR_FIELDS when the return type of an event stream field has more than one field marked @eventCursor."
---

The return type of a subscription field with `@eventStream` can have at most one field marked with `@eventCursor`. Composition reports this error once for each event stream field whose return type has more than one.

# Example

The `cursor` and the `position` field of `NotificationEvent` are both marked with `@eventCursor`.

```graphql
# Source schema: Notifications
type Query {
  notificationById(id: ID!): Notification @lookup
}

type Subscription {
  onNotificationReceived(after: String @eventCursor): NotificationEvent
    @eventStream(message: "{ notification { id } position }")
}

type Notification @key(fields: "id") {
  id: ID!
  text: String!
}

type NotificationEvent {
  notification: Notification!
  cursor: String @eventCursor
  position: String @eventCursor
}
```

Composition reports:

```text
The @eventStream field 'Subscription.onNotificationReceived' in schema 'Notifications' must not declare more than one @eventCursor field on its return type.
```

# Fix

Keep the marker on `cursor` and remove it from `position`.

```graphql
# Source schema: Notifications
type Query {
  notificationById(id: ID!): Notification @lookup
}

type Subscription {
  onNotificationReceived(after: String @eventCursor): NotificationEvent
    @eventStream(message: "{ notification { id } position }")
}

type Notification @key(fields: "id") {
  id: ID!
  text: String!
}

type NotificationEvent {
  notification: Notification!
  cursor: String @eventCursor
  position: String
}
```

# See also

- [Subscriptions](../subscriptions.md)
