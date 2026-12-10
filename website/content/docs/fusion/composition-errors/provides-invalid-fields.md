---
title: "PROVIDES_INVALID_FIELDS"
description: "Composition reports PROVIDES_INVALID_FIELDS when the fields argument of a @provides directive selects fields that are not valid for the return type of the field."
---

The selection set in the `fields` argument of `@provides` must be valid for the type that the field returns, for example every selected field must exist on that type. Composition reports this error once for each `@provides` directive with an invalid selection. The entry lists each problem in its extensions, for example `The field 'nickname' does not exist on the type 'User'.`

# Example

The `@provides` directive on `Review.author` in the Reviews source schema selects `nickname`, which `User` does not define. Reviews declares `User.username` as `@external`.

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
  author: User @provides(fields: "nickname")
}

type User @key(fields: "id") {
  id: ID!
  username: String @external
}
```

Composition reports:

```text
The @provides directive on field 'Review.author' in schema 'Reviews' specifies an invalid field selection.
```

# Fix

Select fields that the returned type defines, here `username`.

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
- [Specification: Provides Invalid Fields](https://graphql.github.io/graphql-federation-spec/draft/#sec-Provides-Invalid-Fields)
