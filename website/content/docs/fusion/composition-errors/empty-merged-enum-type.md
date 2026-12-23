---
title: "EMPTY_MERGED_ENUM_TYPE"
description: "Composition reports EMPTY_MERGED_ENUM_TYPE when every value of a merged enum type is marked as @inaccessible."
---

A value that is marked with `@inaccessible` in any source schema is not part of the merged enum type. Composition reports an enum type that has no accessible value left, unless the type itself is marked with `@inaccessible`.

# Example

The Orders source schema hides `PENDING` and the Shipping source schema hides `DELIVERED`, so no value of `DeliveryStatus` is accessible.

```graphql
# Source schema: Orders
type Query {
  orderById(id: ID!): Order @lookup
}

type Order @key(fields: "id") {
  id: ID!
  status: DeliveryStatus
}

enum DeliveryStatus {
  PENDING @inaccessible
  DELIVERED
}
```

```graphql
# Source schema: Shipping
type Query {
  shipmentById(id: ID!): Shipment @lookup
}

type Shipment @key(fields: "id") {
  id: ID!
  status: DeliveryStatus
}

enum DeliveryStatus {
  PENDING
  DELIVERED @inaccessible
}
```

Composition reports:

```text
The merged enum type 'DeliveryStatus' is empty.
```

# Fix

Remove `@inaccessible` from `DELIVERED` in the Shipping source schema, so that the merged enum type has one accessible value. If no source schema needs the enum type, remove it together with the fields that return it.

```graphql
# Source schema: Shipping
type Query {
  shipmentById(id: ID!): Shipment @lookup
}

type Shipment @key(fields: "id") {
  id: ID!
  status: DeliveryStatus
}

enum DeliveryStatus {
  PENDING
  DELIVERED
}
```

# See also

- [Schema Exposure and Evolution](../schema-exposure-and-evolution.md)
- [Specification: Empty Merged Enum Type](https://graphql.github.io/graphql-federation-spec/draft/#sec-Empty-Merged-Enum-Type)
