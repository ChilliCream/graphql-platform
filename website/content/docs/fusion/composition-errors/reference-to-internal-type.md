---
title: "REFERENCE_TO_INTERNAL_TYPE"
description: "Composition reports REFERENCE_TO_INTERNAL_TYPE when a field of the composed schema returns an object type that is marked as @internal."
---

An object type that every source schema marks with `@internal` is not part of the composed schema. Composition reports each field that returns such a type and is not itself `@internal`.

# Example

The Products source schema marks the type `ProductDetails` as `@internal` while the field `Product.details` returns it.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  details: ProductDetails
}

type ProductDetails @internal {
  weight: Float
}
```

Composition reports:

```text
The merged field 'details' in type 'Product' cannot reference the internal type 'ProductDetails'.
```

Composition also reports [`EMPTY_MERGED_OBJECT_TYPE`](./empty-merged-object-type.md) for `ProductDetails`, which has no fields in the composed schema.

# Fix

Mark the field `Product.details` with `@internal` as well. To expose the data, remove `@internal` from the type `ProductDetails`, or change the return type of the field to a type that is not internal.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  details: ProductDetails @internal
}

type ProductDetails @internal {
  weight: Float
}
```

# See also

- [Schema Exposure and Evolution](../schema-exposure-and-evolution.md)
- [Specification: Reference to Internal Type](https://graphql.github.io/graphql-federation-spec/draft/#sec-Reference-To-Internal-Type)
