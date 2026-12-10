---
title: "CURSOR_MARKER_ON_NON_SUBSCRIPTION_FIELD"
description: "Composition reports CURSOR_MARKER_ON_NON_SUBSCRIPTION_FIELD when @eventCursor is used outside of an event stream subscription field and its return type."
---

The `@eventCursor` marker belongs on an argument of a subscription field with `@eventStream`, or on a field of the return type of such a field. Composition reports each argument and each field that carries the marker anywhere else.

# Example

The Notifications source schema marks the argument `after` of `Query.notifications` and the field `Notification.cursor` with `@eventCursor`. Neither is part of an event stream field.

```graphql
# Source schema: Notifications
type Query {
  notifications(after: String @eventCursor): [Notification!]!
  notificationById(id: ID!): Notification @lookup
}

type Notification @key(fields: "id") {
  id: ID!
  text: String!
  cursor: String @eventCursor
}
```

Composition reports:

```text
The @eventCursor marker 'Query.notifications(after:)' in schema 'Notifications' must be reachable from an @eventStream subscription field.
The @eventCursor marker 'Notification.cursor' in schema 'Notifications' must be reachable from an @eventStream subscription field.
```

# Fix

Remove the `@eventCursor` marker from the argument and from the field.

```graphql
# Source schema: Notifications
type Query {
  notifications(after: String): [Notification!]!
  notificationById(id: ID!): Notification @lookup
}

type Notification @key(fields: "id") {
  id: ID!
  text: String!
  cursor: String
}
```

# See also

- [Subscriptions](../subscriptions.md)
