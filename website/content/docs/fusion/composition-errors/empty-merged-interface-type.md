---
title: "EMPTY_MERGED_INTERFACE_TYPE"
description: "Composition reports EMPTY_MERGED_INTERFACE_TYPE when every field of a merged interface type is marked as @inaccessible."
---

The merged interface type has the fields of all source schemas, and a field that is marked with `@inaccessible` in any source schema is removed from it. Composition reports an interface type that has no field left, unless the type itself is marked with `@inaccessible`.

# Example

The Catalog source schema hides `price` and the Pricing source schema hides `name`, so no field of `Product` is accessible. Each source schema also defines a query field that returns a scalar.

```graphql
# Source schema: Catalog
type Query {
  products: [Product]
  productCount: Int
}

interface Product {
  name: String
  price: Int @inaccessible
}
```

```graphql
# Source schema: Pricing
type Query {
  discountedProducts: [Product]
  discountCount: Int
}

interface Product {
  name: String @inaccessible
  price: Int
}
```

Composition reports:

```text
The merged interface type 'Product' is empty.
```

# Fix

Remove `@inaccessible` from `name` in the Pricing source schema, so that the merged interface type has one accessible field. If no source schema needs the interface type, remove it together with the fields that return it.

```graphql
# Source schema: Pricing
type Query {
  discountedProducts: [Product]
  discountCount: Int
}

interface Product {
  name: String
  price: Int
}
```

# See also

- [Schema Exposure and Evolution](../schema-exposure-and-evolution.md)
- [Specification: Empty Merged Interface Type](https://graphql.github.io/graphql-federation-spec/draft/#sec-Empty-Merged-Interface-Type)
