---
title: "EXTERNAL_ARGUMENT_DEFAULT_MISMATCH"
description: "Composition reports EXTERNAL_ARGUMENT_DEFAULT_MISMATCH when an argument of an @external field has a different default value than the same argument of the field in the source schema that defines it."
---

An `@external` field must declare each of its arguments with the same default value as the source schema that defines the field. Composition reports this error for each external argument with a different default value. A missing default value counts as a difference and appears as `(null)` in the message.

# Example

The Catalog source schema declares `User.locale` as `@external` with the default value `"en-GB"` for the argument `fallback`, and the Accounts source schema defines the field with the default value `"en-US"`. Catalog reads the field with `@require` through the context `userContext` and defines the internal lookups `catalogUserById` and `productById`.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  locale(fallback: String = "en-US"): String!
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
  locale(fallback: String = "en-GB"): String! @external
  products: [Product!]!
}

type Product @key(fields: "id") {
  id: ID!
  name(locale: String! @require(field: "$userContext.locale")): String!
}
```

Composition reports:

```text
The default value '"en-GB"' of external argument 'User.locale(fallback:)' in schema 'Catalog' differs from the default value of '"en-US"' in schema 'Accounts'.
```

# Fix

Declare the default value of the defining source schema on the external argument, here `"en-US"`. Changing the default value in Accounts to `"en-GB"` works as well, as long as both declarations agree.

```graphql
# Source schema: Catalog
type Query {
  me: User
  catalogUserById(id: ID!): User @lookup @internal
  productById(id: ID!): Product @lookup @internal
}

type User @key(fields: "id") @context(name: "userContext") {
  id: ID!
  locale(fallback: String = "en-US"): String! @external
  products: [Product!]!
}

type Product @key(fields: "id") {
  id: ID!
  name(locale: String! @require(field: "$userContext.locale")): String!
}
```

# See also

- [Contextual Field Availability](../field-ownership-and-sharing.md#contextual-field-availability)
