---
title: "EXTERNAL_REQUIRE_COLLISION"
description: "Composition reports EXTERNAL_REQUIRE_COLLISION when an @external field has an argument that is annotated with @require."
---

An `@external` field must not have an argument that is annotated with `@require`. Composition reports this error once for each external field that has such an argument.

# Example

The Catalog source schema declares `User.locale` as `@external` and annotates its argument `country` with `@require`, which reads `User.country` from Accounts. Catalog reads the field with `@require` through the context `userContext` and defines the internal lookups `catalogUserById` and `productById`.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  country: String!
  locale(country: String): String!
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
  locale(country: String @require(field: "country")): String! @external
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

Remove `@require` from the argument, so that the declaration matches the field in Accounts. If Catalog should resolve `User.locale` itself, remove `@external` instead and remove the field from Accounts.

```graphql
# Source schema: Catalog
type Query {
  me: User
  catalogUserById(id: ID!): User @lookup @internal
  productById(id: ID!): Product @lookup @internal
}

type User @key(fields: "id") @context(name: "userContext") {
  id: ID!
  locale(country: String): String! @external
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
