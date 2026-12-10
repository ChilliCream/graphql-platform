---
title: "PROVIDES_DIRECTIVE_IN_FIELDS_ARGUMENT"
description: "Composition reports PROVIDES_DIRECTIVE_IN_FIELDS_ARGUMENT when the fields argument of a @provides directive applies a directive to a selected field."
---

The `fields` argument of `@provides` is a selection set whose fields carry no directive applications. Composition reports this error for each selected field that has a directive, and the message names the field with its path, for example `info.name` for a nested field.

# Example

The Reviews source schema applies the directive `@lowercase` to `username` in the selection of `@provides` on `Review.author`. Reviews declares `User.username` as `@external` and the directive `@lowercase` itself.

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
directive @lowercase on FIELD_DEFINITION

type Query {
  reviewById(id: ID!): Review @lookup
}

type Review @key(fields: "id") {
  id: ID!
  author: User @provides(fields: "username @lowercase")
}

type User @key(fields: "id") {
  id: ID!
  username: String @external
}
```

Composition reports:

```text
The @provides directive on field 'Review.author' in schema 'Reviews' references field 'username', which must not include directive applications.
```

# Fix

Remove the directive application from the selection.

```graphql
# Source schema: Reviews
directive @lowercase on FIELD_DEFINITION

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
- [Specification: Provides Directive in Fields Argument](https://graphql.github.io/graphql-federation-spec/draft/#sec-Provides-Directive-in-Fields-Argument)
