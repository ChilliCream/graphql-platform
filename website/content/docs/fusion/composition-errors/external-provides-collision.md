---
title: "EXTERNAL_PROVIDES_COLLISION"
description: "Composition reports EXTERNAL_PROVIDES_COLLISION when a field is marked with both @external and @provides."
---

A field must not combine `@external`, which declares that another source schema resolves the field, with `@provides`, which declares that the field supplies additional fields of its return type. Composition reports this error for each field that carries both directives.

# Example

The Reviews source schema marks `Review.author` with `@external` and `@provides(fields: "username")`. `Query.latestReview` selects the external field with its own `@provides`, and the Moderation source schema defines `Review.author`.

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
# Source schema: Moderation
type Query {
  moderatedReviewById(id: ID!): Review @lookup
}

type Review @key(fields: "id") {
  id: ID!
  author: User
}

type User @key(fields: "id") {
  id: ID!
}
```

```graphql
# Source schema: Reviews
type Query {
  latestReview: Review @provides(fields: "author { username }")
  reviewById(id: ID!): Review @lookup
}

type Review @key(fields: "id") {
  id: ID!
  author: User @external @provides(fields: "username")
}

type User @key(fields: "id") {
  id: ID!
  username: String @external
}
```

Composition reports:

```text
The external field 'Review.author' in schema 'Reviews' must not be annotated with the @provides directive.
```

# Fix

Remove `@provides` from `Review.author`. The field stays external and `Query.latestReview` keeps selecting it. If Reviews should resolve `Review.author` itself, remove `@external`, mark the field `@shareable` in Reviews and Moderation, and remove the field from the `@provides` of `Query.latestReview`.

```graphql
# Source schema: Reviews
type Query {
  latestReview: Review @provides(fields: "author { username }")
  reviewById(id: ID!): Review @lookup
}

type Review @key(fields: "id") {
  id: ID!
  author: User @external
}

type User @key(fields: "id") {
  id: ID!
  username: String @external
}
```

# See also

- [Contextual Field Availability](../field-ownership-and-sharing.md#contextual-field-availability)
- [Specification: External Provides Collision](https://graphql.github.io/graphql-federation-spec/draft/#sec-External-Provides-Collision)
