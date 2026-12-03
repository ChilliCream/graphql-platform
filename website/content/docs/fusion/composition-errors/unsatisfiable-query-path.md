---
title: "UNSATISFIABLE_QUERY_PATH"
description: "Composition reports UNSATISFIABLE_QUERY_PATH when a field is reachable from a root field but no source schema can resolve it through the available lookups."
---

Composition checks that every field of the composite schema can be resolved on every path from the root types. It reports this error when a path reaches a field that no source schema can serve with the available `@lookup` and `@key` definitions. The message lists the reasons the options failed, and each nested line is the reason its parent option failed. Source-schema node resolution reports a warning instead for a composite `Node` type that the source dispatcher does not cover.

# Example

Clients reach `Order` through `Query.orders` of the Orders source schema and ask for `Order.shippingAddress`, which only the Shipping source schema defines. Shipping has no lookup for `Order`, so the gateway cannot move from Orders to Shipping.

```graphql
# Source schema: Orders
type Query {
  orders: [Order]
  orderById(id: ID!): Order @lookup @internal
}

type Order @key(fields: "id") {
  id: ID!
  number: String
}
```

```graphql
# Source schema: Shipping
type Query {
  shippedOrders: [Order]
}

type Order @key(fields: "id") {
  id: ID!
  shippingAddress: String
}
```

Composition reports:

```text
Unable to access the field 'Order.shippingAddress'.
  Unable to transition between schemas 'ORDERS' and 'SHIPPING' for access to field 'SHIPPING:Order.shippingAddress<String>'.
    No lookups found for type 'Order' in schema 'SHIPPING'.
```

# Fix

Add a lookup for `Order` to the Shipping source schema. With the lookup, the gateway fetches `Order.shippingAddress` by the key `id` of an order that it received from Orders. Marking the lookup with `@internal` keeps it out of the composite schema.

```graphql
# Source schema: Shipping
type Query {
  orderById(id: ID!): Order @lookup @internal
  shippedOrders: [Order]
}

type Order @key(fields: "id") {
  id: ID!
  shippingAddress: String
}
```

# Source-schema node resolution

With source-schema node resolution, composition reports a composite `Node` type that the `Node` dispatcher of a source schema does not cover as a warning with this code instead of an error. The source resolver then returns `null` or an error for that type at runtime. Confirm that this behavior is intended. See [Configure node resolution](../connectors/apollofederation.md#configure-node-resolution).

# See also

- [Entities and Lookups](../entities-and-lookups.md)
- [Specification: Unsatisfiable Query Path](https://graphql.github.io/graphql-federation-spec/draft/#sec-Unsatisfiable-Query-Path)
