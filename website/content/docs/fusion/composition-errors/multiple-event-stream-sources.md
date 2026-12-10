---
title: "MULTIPLE_EVENT_STREAM_SOURCES"
description: "Composition reports MULTIPLE_EVENT_STREAM_SOURCES when source schemas declare the same shareable subscription field with different @eventStream sources."
---

Several source schemas can declare the same subscription field with `@shareable` and `@eventStream`, provided that every declaration describes the same event source. When every declaration is shareable, composition compares the broker, the topics (including the topics derived from the field and its arguments), the message and the names of the `@eventCursor` argument and field, ignoring the order of topics and of selections, and reports this error once for the field when they differ.

# Example

The Products and the Inventory source schema both declare `Subscription.onPriceChanged` with `@shareable`. They subscribe to different topics.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Subscription {
  onPriceChanged: PriceChanged
    @shareable
    @eventStream(
      topics: ["products.price-changed"]
      message: "{ productId price }"
    )
}

type Product @key(fields: "id") {
  id: ID!
  name: String!
}

type PriceChanged @shareable {
  productId: ID!
  price: Float!
}
```

```graphql
# Source schema: Inventory
type Query {
  stockById(id: ID!): Stock @lookup
}

type Subscription {
  onPriceChanged: PriceChanged
    @shareable
    @eventStream(
      topics: ["inventory.price-changed"]
      message: "{ productId price }"
    )
}

type Stock @key(fields: "id") {
  id: ID!
  quantity: Int!
}

type PriceChanged @shareable {
  productId: ID!
  price: Float!
}
```

Composition reports:

```text
The shareable subscription field 'Subscription.onPriceChanged' in schema 'Inventory' must declare the same @eventStream source in every source schema.
```

# Fix

Declare the same topics in both source schemas. Here the Inventory source schema subscribes to `products.price-changed`. Alternatively, remove the field from one of the source schemas.

```graphql
# Source schema: Inventory
type Query {
  stockById(id: ID!): Stock @lookup
}

type Subscription {
  onPriceChanged: PriceChanged
    @shareable
    @eventStream(
      topics: ["products.price-changed"]
      message: "{ productId price }"
    )
}

type Stock @key(fields: "id") {
  id: ID!
  quantity: Int!
}

type PriceChanged @shareable {
  productId: ID!
  price: Float!
}
```

# See also

- [Subscriptions](../subscriptions.md)
