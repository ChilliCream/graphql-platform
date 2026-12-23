---
title: "EXTERNAL_ARGUMENT_TYPE_MISMATCH"
description: "Composition reports EXTERNAL_ARGUMENT_TYPE_MISMATCH when an argument of an @external field has a different type than the same argument of the field in the source schema that defines it."
---

The arguments of an `@external` field must have exactly the types of the arguments in the source schema that defines the field, including nullability and list nesting. Composition reports this error for each external argument with a different type.

# Example

The Catalog source schema declares the argument `fallback` of the external field `User.locale` as `String!`, and the Accounts source schema defines it as `String`. Catalog reads the field with `@require` through the context `userContext` and defines the internal lookups `catalogUserById` and `productById`.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  locale(fallback: String): String!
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
  locale(fallback: String!): String! @external
  products: [Product!]!
}

type Product @key(fields: "id") {
  id: ID!
  name(locale: String! @require(field: "$userContext.locale")): String!
}
```

Composition reports:

```text
The argument 'fallback' on external field 'User.locale' in schema 'Catalog' has a different type (String!) than it does in schema 'Accounts' (String).
```

# Fix

Declare the argument with the type of the defining source schema, here `String`. Changing the type in Accounts to `String!` works as well, as long as both declarations agree.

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
