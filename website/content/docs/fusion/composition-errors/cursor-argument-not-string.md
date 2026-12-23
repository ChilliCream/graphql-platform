---
title: "CURSOR_ARGUMENT_NOT_STRING"
description: "Composition reports CURSOR_ARGUMENT_NOT_STRING when an argument marked @eventCursor on an event stream field is not of type String."
---

An argument that is marked with `@eventCursor` on a subscription field with `@eventStream` receives the resume cursor of the stream. Its type must be `String` or `String!`. Composition reports this error for each such argument with another type, a list type included.

# Example

The Notifications source schema marks the argument `after` of `Subscription.onNotificationReceived` with `@eventCursor` and declares it as `Int`.

```graphql
# Source schema: Notifications
type Query {
  notificationById(id: ID!): Notification @lookup
}

type Subscription {
  onNotificationReceived(after: Int @eventCursor): NotificationEvent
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

Composition reports:

```text
The @eventCursor argument 'Subscription.onNotificationReceived(after:)' in schema 'Notifications' must be of type String.
```

# Fix

Declare the argument `after` as `String`.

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
