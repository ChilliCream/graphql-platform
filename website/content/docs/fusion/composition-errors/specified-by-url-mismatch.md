---
title: "SPECIFIED_BY_URL_MISMATCH"
description: "Composition reports the warning SPECIFIED_BY_URL_MISMATCH when a scalar type declares different specified-by URLs in two source schemas."
---

A scalar type that more than one source schema defines should declare the same `@specifiedBy` URL in each of them. This diagnostic is a warning: composition succeeds and reports it for each pair of consecutive definitions with different URLs. A definition without a `@specifiedBy` URL differs from one with a URL, and the message shows `null` for it.

# Example

The Orders source schema points `DateTime` at one specification, and the Shipping source schema points it at another.

```graphql
# Source schema: Orders
type Query {
  orderCreatedAt(id: ID!): DateTime
}

scalar DateTime
  @specifiedBy(url: "https://scalars.graphql.org/andimarek/date-time.html")
```

```graphql
# Source schema: Shipping
type Query {
  shipmentShippedAt(id: ID!): DateTime
}

scalar DateTime @specifiedBy(url: "https://www.rfc-editor.org/rfc/rfc3339")
```

Composition reports:

```text
The scalar type 'DateTime' has a different specified-by URL in schema 'Orders' (https://scalars.graphql.org/andimarek/date-time.html) than it does in schema 'Shipping' (https://www.rfc-editor.org/rfc/rfc3339).
```

# Fix

Declare the URL of the Orders source schema in the Shipping source schema as well.

```graphql
# Source schema: Shipping
type Query {
  shipmentShippedAt(id: ID!): DateTime
}

scalar DateTime
  @specifiedBy(url: "https://scalars.graphql.org/andimarek/date-time.html")
```

# See also

- [Composition](../composition.md)
- [Specification: Merge Scalar Types](https://graphql.github.io/graphql-federation-spec/draft/#sec-Merge-Scalar-Types)
