---
title: "PROVIDES_FIELDS_MISSING_EXTERNAL"
description: "Composition reports PROVIDES_FIELDS_MISSING_EXTERNAL when the fields argument of a @provides directive selects a field that is not marked @external."
---

Every field that the `fields` argument of `@provides` selects must be marked with `@external` in the source schema that declares the directive. Composition reports this error for each selected field that is not external, and the message names the field as `Type.field`.

# Example

The `@provides` directive on `Review.author` in the Reviews source schema selects `User.username`, which Reviews does not mark as `@external`.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  username: String
}
```

```graphql
# Source schema: Reviews
type Query {
  reviewById(id: ID!): Review @lookup
}

type Review @key(fields: "id") {
  id: ID!
  author: User @provides(fields: "username")
}

type User @key(fields: "id") {
  id: ID!
  username: String
}
```

Composition reports:

```text
The @provides directive on field 'Review.author' in schema 'Reviews' references field 'User.username', which must be marked as external.
```

# Fix

Mark the selected field with `@external`. If Reviews can resolve `User.username` on every path, remove the `@provides` directive and mark the field `@shareable` in Accounts and Reviews instead.

```graphql
# Source schema: Reviews
type Query {
  reviewById(id: ID!): Review @lookup
}

type Review @key(fields: "id") {
  id: ID!
  author: User @provides(fields: "username")
}

type User @key(fields: "id") {
  id: ID!
  username: String @external
}
```

# See also

- [Declaring Contextually Available Fields](../data-requirements-and-mapping.md#declaring-contextually-available-fields)
- [Specification: Provides Fields Missing External](https://graphql.github.io/graphql-federation-spec/draft/#sec-Provides-Fields-Missing-External)
