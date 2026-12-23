---
title: "ROOT_SUBSCRIPTION_USED"
description: "Composition reports ROOT_SUBSCRIPTION_USED when the root subscription type of a source schema is not named Subscription."
---

Fusion requires the root subscription type of a source schema to be named `Subscription`. A type named `Subscription` that is not the root subscription type is not allowed either.

# Example

The Orders source schema names its root subscription type `RootSubscription`.

```graphql
# Source schema: Orders
schema {
  query: Query
  subscription: RootSubscription
}

type Query {
  orderById(id: ID!): Order
}

type RootSubscription {
  onOrderShipped: Order
}

type Order {
  id: ID!
}
```

Composition reports:

```text
The root subscription type in schema 'Orders' must be named 'Subscription'.
```

# Fix

Rename the root subscription type to `Subscription`.

```graphql
# Source schema: Orders
schema {
  query: Query
  subscription: Subscription
}

type Query {
  orderById(id: ID!): Order
}

type Subscription {
  onOrderShipped: Order
}

type Order {
  id: ID!
}
```

# See also

- [Composition](../composition.md)
- [Specification: Root Subscription Used](https://graphql.github.io/graphql-federation-spec/draft/#sec-Root-Subscription-Used)
