---
title: "PROVIDES_INVALID_FIELDS_TYPE"
description: "Composition reports PROVIDES_INVALID_FIELDS_TYPE when the fields argument of a @provides directive is not a string."
---

The `fields` argument of `@provides` must be a string that holds a selection set. Composition reports this error for each `@provides` directive whose `fields` argument is a value of another kind, such as an integer.

# Example

The `@provides` directive on `Review.author` in the Reviews source schema passes the integer `123` as `fields`. Reviews declares `User.username` as `@external`.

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
  author: User @provides(fields: 123)
}

type User @key(fields: "id") {
  id: ID!
  username: String @external
}
```

Composition reports:

```text
The @provides directive on field 'Review.author' in schema 'Reviews' must specify a string value for the 'fields' argument.
```

# Fix

Pass the selection set as a string, here `"username"`.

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
- [Specification: Provides Invalid Fields Type](https://graphql.github.io/graphql-federation-spec/draft/#sec-Provides-Invalid-Fields-Type)
