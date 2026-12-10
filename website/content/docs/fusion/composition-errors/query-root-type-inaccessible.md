---
title: "QUERY_ROOT_TYPE_INACCESSIBLE"
description: "Composition reports QUERY_ROOT_TYPE_INACCESSIBLE when the root query type of a source schema is marked as @inaccessible."
---

The root query type of a source schema cannot be marked with `@inaccessible`. Composition reports each source schema whose root query type carries the directive.

# Example

The Products source schema marks its root query type as `@inaccessible`.

```graphql
# Source schema: Products
type Query @inaccessible {
  productById(id: ID!): Product
}

type Product {
  id: ID!
  name: String
}
```

Composition reports:

```text
The root query type in schema 'Products' must be accessible.
```

# Fix

Remove `@inaccessible` from the root query type.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product
}

type Product {
  id: ID!
  name: String
}
```

# See also

- [Schema Exposure and Evolution](../schema-exposure-and-evolution.md)
- [Specification: Query Root Type Inaccessible](https://graphql.github.io/graphql-federation-spec/draft/#sec-Query-Root-Type-Inaccessible)
