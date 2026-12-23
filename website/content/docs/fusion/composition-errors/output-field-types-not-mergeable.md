---
title: "OUTPUT_FIELD_TYPES_NOT_MERGEABLE"
description: "Composition reports OUTPUT_FIELD_TYPES_NOT_MERGEABLE when the return types of a field in different source schemas cannot be unified."
---

A field that more than one source schema defines must have a return type that composition can unify. Leaf types (scalars and enums) must have the same name and kind, and the list structure must be the same. Object, interface and union types merge when one of the declared types is a supertype of the others, and differences in nullability merge automatically.

# Example

The Catalog source schema declares `Product.price` as `Float`, and the Pricing source schema declares it as `Int`.

```graphql
# Source schema: Catalog
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  price: Float @shareable
}
```

```graphql
# Source schema: Pricing
type Query {
  pricedProductById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  price: Int @shareable
}
```

Composition reports:

```text
The output field 'Product.price' has a different type shape in schema 'Catalog' than it does in schema 'Pricing'.
```

# Fix

Change the return type of `Product.price` in the Pricing source schema to `Float`. To use `Int`, change it in the Catalog source schema instead.

```graphql
# Source schema: Pricing
type Query {
  pricedProductById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  price: Float @shareable
}
```

# See also

- [Composition](../composition.md)
- [Specification: Output Field Types Mergeable](https://graphql.github.io/graphql-federation-spec/draft/#sec-Output-Field-Types-Mergeable)
