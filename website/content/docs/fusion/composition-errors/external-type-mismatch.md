---
title: "EXTERNAL_TYPE_MISMATCH"
description: "Composition reports EXTERNAL_TYPE_MISMATCH when an @external field has a different type than the same field in the source schema that defines it."
---

The type of an `@external` field must be exactly the type of the field in the source schema that defines it, including nullability and list nesting. Composition reports this error for each external declaration with a different type.

# Example

The Reviews source schema declares `Product.name` as `String`, and the Products source schema defines it as `String!`.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  name: String!
}
```

```graphql
# Source schema: Reviews
type Query {
  reviewById(id: ID!): Review @lookup
}

type Review @key(fields: "id") {
  id: ID!
  product: Product @provides(fields: "name")
}

type Product @key(fields: "id") {
  id: ID!
  name: String @external
}
```

Composition reports:

```text
The external field 'Product.name' in schema 'Reviews' has a different type (String) than it does in schema 'Products' (String!).
```

# Fix

Declare the external field with the type of the defining source schema, here `String!`. Changing the type in Products to `String` works as well, as long as both declarations agree.

```graphql
# Source schema: Reviews
type Query {
  reviewById(id: ID!): Review @lookup
}

type Review @key(fields: "id") {
  id: ID!
  product: Product @provides(fields: "name")
}

type Product @key(fields: "id") {
  id: ID!
  name: String! @external
}
```

# See also

- [Contextual Field Availability](../field-ownership-and-sharing.md#contextual-field-availability)
- [Specification: External Type Mismatch](https://graphql.github.io/graphql-federation-spec/draft/#sec-External-Type-Mismatch)
