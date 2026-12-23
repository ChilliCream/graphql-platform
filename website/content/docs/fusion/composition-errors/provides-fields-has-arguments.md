---
title: "PROVIDES_FIELDS_HAS_ARGUMENTS"
description: "Composition reports PROVIDES_FIELDS_HAS_ARGUMENTS when the fields argument of a @provides directive selects a field that has arguments."
---

A field that the `fields` argument of `@provides` selects must not have arguments, also in nested selections. Composition reports this error for each selected field that declares arguments, and the message names the field as `Type.field`.

# Example

The `@provides` directive on `Review.author` in the Reviews source schema selects `User.displayName`, which has the argument `format`. The Accounts source schema defines the field with the same argument and also defines `User.username`.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  username: String
  displayName(format: String = "short"): String
}
```

```graphql
# Source schema: Reviews
type Query {
  reviewById(id: ID!): Review @lookup
}

type Review @key(fields: "id") {
  id: ID!
  author: User @provides(fields: "displayName")
}

type User @key(fields: "id") {
  id: ID!
  displayName(format: String = "short"): String @external
}
```

Composition reports:

```text
The @provides directive on field 'Review.author' in schema 'Reviews' references field 'User.displayName', which must not have arguments.
```

# Fix

Select a field without arguments, here `username`, and declare it as `@external` instead of `User.displayName`. Removing the argument from `User.displayName` in every source schema works as well.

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
- [Specification: Provides Fields Has Arguments](https://graphql.github.io/graphql-federation-spec/draft/#sec-Provides-Fields-Has-Arguments)
