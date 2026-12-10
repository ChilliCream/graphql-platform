---
title: "EXTERNAL_MISSING_ON_BASE"
description: "Composition reports EXTERNAL_MISSING_ON_BASE when a field is marked @external and no other source schema defines it without @external."
---

A field that a source schema marks with `@external` must be defined without `@external` in at least one other source schema. Composition reports this error for each external declaration that has no such definition, so a field that is `@external` in every source schema is reported once per source schema.

# Example

The Reviews source schema marks `Product.name` as `@external` and selects it with `@provides` on `Review.product`, but the Products source schema does not define the field. Reviews also defines the internal lookup `reviewedProductById`.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
}
```

```graphql
# Source schema: Reviews
type Query {
  reviewById(id: ID!): Review @lookup
  reviewedProductById(id: ID!): Product @lookup @internal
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
The external field 'Product.name' in schema 'Reviews' is not defined (non-external) in any other schema.
```

# Fix

Define the field in the source schema that owns it, here Products. If Reviews owns the field instead, remove `@external` and the `@provides` argument that selects it.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  name: String
}
```

# See also

- [Contextual Field Availability](../field-ownership-and-sharing.md#contextual-field-availability)
- [Specification: External Missing on Base](https://graphql.github.io/graphql-federation-spec/draft/#sec-External-Missing-on-Base)
