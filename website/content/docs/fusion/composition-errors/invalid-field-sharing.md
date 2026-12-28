---
title: "INVALID_FIELD_SHARING"
description: "Composition reports INVALID_FIELD_SHARING when more than one source schema defines a field and not all of them mark it as shareable."
---

A field of an object type has one owner by default. When two or more source schemas define the same field, each of them must declare with `@shareable` that it resolves the field the same way as the others. Composition reports this error once for every definition that is not shareable.

# Example

The Accounts and the Reviews source schema both define `User.name`, and neither marks it as shareable.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  name: String
}
```

```graphql
# Source schema: Reviews
type Query {
  reviewerById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  name: String
}
```

Composition reports:

```text
The field 'User.name' in schema 'Accounts' must be shareable.
The field 'User.name' in schema 'Reviews' must be shareable.
```

# Fix

Both source schemas resolve the name of a user the same way, so both mark the field with `@shareable`. Marking the type `User` with `@shareable` makes all of its fields shareable. If only one source schema should resolve the field, remove it from the other one instead. To move the field from one source schema to another, use `@override`.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  name: String @shareable
}
```

```graphql
# Source schema: Reviews
type Query {
  reviewerById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  name: String @shareable
}
```

# See also

- [Field Ownership](../field-ownership-and-sharing.md)
- [Specification: Invalid Field Sharing](https://graphql.github.io/graphql-federation-spec/draft/#sec-Invalid-Field-Sharing)
