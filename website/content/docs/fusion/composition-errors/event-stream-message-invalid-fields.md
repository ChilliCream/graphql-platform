---
title: "EVENT_STREAM_MESSAGE_INVALID_FIELDS"
description: "Composition reports EVENT_STREAM_MESSAGE_INVALID_FIELDS when the message of an @eventStream directive is not a valid selection set on the return type of the field."
---

The `message` argument of `@eventStream` is a selection set over the return type of the subscription field. Composition validates it against that type and reports this error for each directive with a message that is not valid. The validation errors are attached to the entry in the `errors` extension.

# Example

The Publishing source schema selects the field `headline` in the message of `Subscription.onArticlePublished`, but `Article` has no such field.

```graphql
# Source schema: Publishing
type Query {
  articleById(id: ID!): Article @lookup
}

type Subscription {
  onArticlePublished: Article @eventStream(message: "{ headline }")
}

type Article @key(fields: "id") {
  id: ID!
  title: String!
}
```

Composition reports:

```text
The @eventStream directive on field 'Subscription.onArticlePublished' in schema 'Publishing' specifies an invalid message selection.
```

The `errors` extension of the entry holds `The field 'headline' does not exist on the type 'Article'.`

# Fix

Select a field that `Article` defines. Here the message selects `id`.

```graphql
# Source schema: Publishing
type Query {
  articleById(id: ID!): Article @lookup
}

type Subscription {
  onArticlePublished: Article @eventStream(message: "{ id }")
}

type Article @key(fields: "id") {
  id: ID!
  title: String!
}
```

# Other invalid messages

The message of the entry is the same for every invalid selection. The `errors` extension tells them apart. Besides an unknown field, composition validates, among others, these cases:

- A field of a composite type is selected without a selection set of its own.
- A scalar field is selected with a selection set of its own.
- A type condition names a type that is not a possible type of the field: `The type 'Review' is not a possible type of type 'Node'.`

# See also

- [Subscriptions](../subscriptions.md)
