---
title: "EXTERNAL_ARGUMENT_MISSING"
description: "Composition reports EXTERNAL_ARGUMENT_MISSING when an @external field does not declare an argument that the field defines in another source schema."
---

An `@external` field must declare every argument that the source schema defining the field declares. Composition reports this error for each argument that an `@external` declaration is missing.

# Example

The Accounts source schema defines `User.locale` with the argument `fallback`, which is `@inaccessible`, and the Catalog source schema declares the field as `@external` without it. Catalog reads the field with `@require` through the context `userContext` and defines the internal lookups `catalogUserById` and `productById`.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  locale(fallback: String @inaccessible): String!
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
  locale: String! @external
  products: [Product!]!
}

type Product @key(fields: "id") {
  id: ID!
  name(locale: String! @require(field: "$userContext.locale")): String!
}
```

Composition reports:

```text
The external field 'User.locale' in schema 'Catalog' must define the argument 'fallback'.
```

An argument that is not `@inaccessible` is also reported as [`FIELD_ARGUMENT_NOT_SHARED`](./field-argument-not-shared.md), or as [`FIELD_WITH_MISSING_REQUIRED_ARGUMENT`](./field-with-missing-required-argument.md) when it is required.

# Fix

Add the argument to the `@external` declaration with the type it has in Accounts.

```graphql
# Source schema: Catalog
type Query {
  me: User
  catalogUserById(id: ID!): User @lookup @internal
  productById(id: ID!): Product @lookup @internal
}

type User @key(fields: "id") @context(name: "userContext") {
  id: ID!
  locale(fallback: String): String! @external
  products: [Product!]!
}

type Product @key(fields: "id") {
  id: ID!
  name(locale: String! @require(field: "$userContext.locale")): String!
}
```

# See also

- [Contextual Field Availability](../field-ownership-and-sharing.md#contextual-field-availability)
