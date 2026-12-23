---
title: "EXTERNAL_OVERRIDE_COLLISION"
description: "Composition reports EXTERNAL_OVERRIDE_COLLISION when a field is marked with both @external and @override."
---

A field must not combine `@external`, which declares that another source schema resolves the field, with `@override`, which moves the ownership of the field to the declaring source schema. Composition reports this error for each field that carries both directives.

# Example

The Reviews source schema marks `User.username` with `@external` and `@override(from: "Accounts")`, and selects the field with `@provides` on `Review.author`. Reviews also defines the internal lookup `reviewUserById`.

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
  reviewUserById(id: ID!): User @lookup @internal
}

type Review @key(fields: "id") {
  id: ID!
  author: User @provides(fields: "username")
}

type User @key(fields: "id") {
  id: ID!
  username: String @external @override(from: "Accounts")
}
```

Composition reports:

```text
The external field 'User.username' in schema 'Reviews' must not be annotated with the @override directive.
```

# Fix

Remove `@override`. The field stays external and Accounts keeps resolving it. If Reviews should take over the field from Accounts, keep `@override`, remove `@external` and remove the `@provides` argument that selects the field.

```graphql
# Source schema: Reviews
type Query {
  reviewById(id: ID!): Review @lookup
  reviewUserById(id: ID!): User @lookup @internal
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

- [Contextual Field Availability](../field-ownership-and-sharing.md#contextual-field-availability)
- [Specification: External Override Collision](https://graphql.github.io/graphql-federation-spec/draft/#sec-External-Override-Collision)
