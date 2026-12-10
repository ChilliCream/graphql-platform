---
title: "PROVIDES_INVALID_SYNTAX"
description: "Composition reports PROVIDES_INVALID_SYNTAX when the fields argument of a @provides directive is not a valid selection set."
---

The `fields` argument of `@provides` is a string that must parse as a GraphQL selection set. Composition reports this error for each `@provides` directive whose `fields` string cannot be parsed, for example because of an unbalanced brace.

# Example

The `@provides` directive on `Review.author` in the Reviews source schema passes the string `"{ username "`, which has an opening brace and no closing brace. Reviews declares `User.username` as `@external`.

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
  author: User @provides(fields: "{ username ")
}

type User @key(fields: "id") {
  id: ID!
  username: String @external
}
```

Composition reports:

```text
The @provides directive on field 'Review.author' in schema 'Reviews' contains invalid syntax in the 'fields' argument.
```

# Fix

Write the string as a valid selection set, here `"username"`.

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
- [Specification: Provides Invalid Syntax](https://graphql.github.io/graphql-federation-spec/draft/#sec-Provides-Invalid-Syntax)
