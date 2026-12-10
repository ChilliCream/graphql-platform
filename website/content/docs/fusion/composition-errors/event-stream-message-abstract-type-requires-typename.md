---
title: "EVENT_STREAM_MESSAGE_ABSTRACT_TYPE_REQUIRES_TYPENAME"
description: "Composition reports EVENT_STREAM_MESSAGE_ABSTRACT_TYPE_REQUIRES_TYPENAME when the message of an @eventStream directive selects an interface or union type without selecting __typename."
---

The `message` of an `@eventStream` directive must select `__typename` at every position that has an interface or union type. Composition reports this error for each source schema declaration with a message that does not, including positions below fields and inline fragments.

# Example

The `Subscription.onContentPublished` field of the Publishing source schema returns the interface `Content`. Its message selects fields of `Article` and `Video` but not `__typename`.

```graphql
# Source schema: Publishing
type Query {
  articleById(id: ID!): Article @lookup
}

type Subscription {
  onContentPublished: Content
    @eventStream(message: "{ ... on Article { id } ... on Video { id } }")
}

interface Content {
  id: ID!
}

type Article implements Content @key(fields: "id") {
  id: ID!
  title: String!
}

type Video implements Content {
  id: ID!
}
```

Composition reports:

```text
The @eventStream directive on field 'Subscription.onContentPublished' in schema 'default' selects an abstract type but its message does not include '__typename' at that level, which is required to resolve the concrete type at runtime.
```

The message names the composed schema `default` in place of the source schema Publishing.

# Fix

Select `__typename` in the message at the level of the interface.

```graphql
# Source schema: Publishing
type Query {
  articleById(id: ID!): Article @lookup
}

type Subscription {
  onContentPublished: Content
    @eventStream(
      message: "{ __typename ... on Article { id } ... on Video { id } }"
    )
}

interface Content {
  id: ID!
}

type Article implements Content @key(fields: "id") {
  id: ID!
  title: String!
}

type Video implements Content {
  id: ID!
}
```

# See also

- [Subscriptions](../subscriptions.md)
