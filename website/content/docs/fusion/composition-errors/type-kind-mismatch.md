---
title: "TYPE_KIND_MISMATCH"
description: "Composition reports TYPE_KIND_MISMATCH when the same type name is a different kind of type in two source schemas."
---

A type name must denote the same kind of type in every source schema that defines it. An object type in one source schema cannot share its name with an interface, union, enum, input object or scalar in another.

# Example

The Catalog source schema defines `Product` as an object type, and the Reviews source schema defines it as an interface.

```graphql
# Source schema: Catalog
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  name: String
}
```

```graphql
# Source schema: Reviews
type Query {
  reviews: [Review]
}

interface Product {
  id: ID!
}

type Review {
  id: ID!
  product: Product
}
```

Composition reports:

```text
The type 'Product' has a different kind in schema 'Catalog' (Object) than it does in schema 'Reviews' (Interface).
```

# Fix

Rename the interface in the Reviews source schema to `Reviewable`. To share the type, define `Product` as an object type in the Reviews source schema instead, or rename the object type in the Catalog source schema.

```graphql
# Source schema: Reviews
type Query {
  reviews: [Review]
}

interface Reviewable {
  id: ID!
}

type Review {
  id: ID!
  product: Reviewable
}
```

# See also

- [Composition](../composition.md)
- [Specification: Type Kind Mismatch](https://graphql.github.io/graphql-federation-spec/draft/#sec-Type-Kind-Mismatch)
