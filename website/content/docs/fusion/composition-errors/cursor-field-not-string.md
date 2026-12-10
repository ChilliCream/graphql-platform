---
title: "CURSOR_FIELD_NOT_STRING"
description: "Composition reports CURSOR_FIELD_NOT_STRING when a field marked @eventCursor on the return type of an event stream field is not of type String."
---

A field that is marked with `@eventCursor` on the return type of a subscription field with `@eventStream` carries the cursor of each event. Its type must be `String` or `String!`. Composition reports this error for each such field with another type, a list type included.

# Example

The `cursor` field of `NotificationEvent` is marked with `@eventCursor` and declared as `Int`.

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
  cursor: Int @eventCursor
}
```

Composition reports:

```text
The @eventCursor field 'NotificationEvent.cursor' in schema 'Notifications' must be of type String.
```

# Fix

Declare the field `cursor` as `String`.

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
