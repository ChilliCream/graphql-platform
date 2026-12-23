---
title: "ROOT_QUERY_USED"
description: "Composition reports ROOT_QUERY_USED when the root query type of a source schema is not named Query."
---

Fusion requires the root query type of a source schema to be named `Query`. A type named `Query` that is not the root query type is not allowed either. See [Getting Started](../getting-started.md) for the expected schema layout.

# Example

The Products source schema names its root query type `RootQuery`.

```graphql
# Source schema: Products
schema {
  query: RootQuery
}

type RootQuery {
  productById(id: ID!): Product
}

type Product {
  id: ID!
  name: String
}
```

Composition reports:

```text
The root query type in schema 'Products' must be named 'Query'.
```

# Fix

Rename the root query type to `Query`.

```graphql
# Source schema: Products
schema {
  query: Query
}

type Query {
  productById(id: ID!): Product
}

type Product {
  id: ID!
  name: String
}
```

# See also

- [Composition](../composition.md)
- [Specification: Root Query Used](https://graphql.github.io/graphql-federation-spec/draft/#sec-Root-Query-Used)
