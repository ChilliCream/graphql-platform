---
title: "ROOT_MUTATION_USED"
description: "Composition reports ROOT_MUTATION_USED when the root mutation type of a source schema is not named Mutation."
---

Fusion requires the root mutation type of a source schema to be named `Mutation`. A type named `Mutation` that is not the root mutation type is not allowed either.

# Example

The Orders source schema names its root mutation type `RootMutation`.

```graphql
# Source schema: Orders
schema {
  query: Query
  mutation: RootMutation
}

type Query {
  orderById(id: ID!): Order
}

type RootMutation {
  cancelOrder(id: ID!): Order
}

type Order {
  id: ID!
}
```

Composition reports:

```text
The root mutation type in schema 'Orders' must be named 'Mutation'.
```

# Fix

Rename the root mutation type to `Mutation`.

```graphql
# Source schema: Orders
schema {
  query: Query
  mutation: Mutation
}

type Query {
  orderById(id: ID!): Order
}

type Mutation {
  cancelOrder(id: ID!): Order
}

type Order {
  id: ID!
}
```

# See also

- [Composition](../composition.md)
- [Specification: Root Mutation Used](https://graphql.github.io/graphql-federation-spec/draft/#sec-Root-Mutation-Used)
