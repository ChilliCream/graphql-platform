---
title: "EXTERNAL_REQUIRE_COLLISION"
description: "Composition reports EXTERNAL_REQUIRE_COLLISION when an @external field has an argument that is annotated with @require."
---

An `@external` field must not have an argument that is annotated with `@require`. Composition reports this error once for each external field that has such an argument.

# Example

The Catalog source schema declares `User.locale` as `@external` and annotates its argument `userId` with `@require`. Catalog reads the field with `@require` through the context `userContext` and defines the internal lookups `catalogUserById` and `productById`.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  locale(userId: ID): String!
}
```

```graphql
# Source schema: Catalog
type Query {
  me: User
  catalogUserById(id: ID!): User @lookup @internal
  productById(id: ID!): Product @lookup @internal
}

type User @key(fields: "id") @context(name: "userContext") {
  id: ID!
  locale(userId: ID @require(field: "id")): String! @external
  products: [Product!]!
}

type Product @key(fields: "id") {
  id: ID!
  name(locale: String! @require(field: "$userContext.locale")): String!
}
```

Composition reports:

```text
The external field 'User.locale' in schema 'Catalog' must not have arguments that are annotated with the @require directive.
```

# Fix

Remove `@require` from the argument, so that the declaration matches the field in Accounts.

```graphql
# Source schema: Catalog
type Query {
  me: User
  catalogUserById(id: ID!): User @lookup @internal
  productById(id: ID!): Product @lookup @internal
}

type User @key(fields: "id") @context(name: "userContext") {
  id: ID!
  locale(userId: ID): String! @external
  products: [Product!]!
}

type Product @key(fields: "id") {
  id: ID!
  name(locale: String! @require(field: "$userContext.locale")): String!
}
```

# See also

- [Contextual Field Availability](../field-ownership-and-sharing.md#contextual-field-availability)
- [Specification: External Require Collision](https://graphql.github.io/graphql-federation-spec/draft/#sec-External-Require-Collision)
