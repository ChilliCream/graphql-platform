---
title: "ENUM_VALUES_MISMATCH"
description: "Composition reports ENUM_VALUES_MISMATCH when an enum type does not define the same values in every source schema that defines it."
---

An enum type that more than one source schema defines must declare the same values in each of them. Composition reports this error once for every value that a source schema's enum lacks.

# Example

The Orders source schema defines `OrderStatus` without the value `CANCELLED` that the Shipping source schema defines.

```graphql
# Source schema: Orders
type Query {
  orderById(id: ID!): Order @lookup
}

type Order @key(fields: "id") {
  id: ID!
  status: OrderStatus @shareable
}

enum OrderStatus {
  PENDING
  SHIPPED
}
```

```graphql
# Source schema: Shipping
type Query {
  fulfillmentById(id: ID!): Order @lookup
}

type Order @key(fields: "id") {
  id: ID!
  status: OrderStatus @shareable
}

enum OrderStatus {
  PENDING
  SHIPPED
  CANCELLED
}
```

Composition reports:

```text
The enum type 'OrderStatus' in schema 'Orders' must define the value 'CANCELLED'.
```

# Fix

Add the value `CANCELLED` to `OrderStatus` in the Orders source schema. To drop the value instead, remove it from the Shipping source schema.

```graphql
# Source schema: Orders
type Query {
  orderById(id: ID!): Order @lookup
}

type Order @key(fields: "id") {
  id: ID!
  status: OrderStatus @shareable
}

enum OrderStatus {
  PENDING
  SHIPPED
  CANCELLED
}
```

# Merge behavior

By default, composition requires every definition of an enum to declare the same values. When at least one Apollo Federation connector source schema is part of the composition, enums that are used only in output positions merge their values by union, and composition does not report this error for them.

The `enumValuesMergeBehavior` merger setting overrides this detection in either direction. It accepts `auto` (the default), `strict` and `union`.

Enums that are used in any input position, including through `@key` or `@requires`, always require identical value sets.

# See also

- [Composition](../composition.md)
- [Specification: Enum Values Mismatch](https://graphql.github.io/graphql-federation-spec/draft/#sec-Enum-Values-Mismatch)
