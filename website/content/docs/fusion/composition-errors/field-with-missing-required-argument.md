---
title: "FIELD_WITH_MISSING_REQUIRED_ARGUMENT"
description: "Composition reports FIELD_WITH_MISSING_REQUIRED_ARGUMENT when a source schema does not define an argument that another source schema requires on the same field."
---

Arguments are merged by intersection. An argument that is required (non-null) in one source schema must be defined as required in every source schema that defines the field. An argument marked with `@require` is treated as non-required. Composition reports a source schema that does not define the argument or that marks it with `@require`, and it does not report one that defines the argument as nullable.

# Example

The Catalog source schema requires the argument `currency` on `Product.price`, and the Pricing source schema defines the field without it.

```graphql
# Source schema: Catalog
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  price(currency: String!): Float @shareable
}
```

```graphql
# Source schema: Pricing
type Query {
  pricedProductById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  price: Float @shareable
}
```

Composition reports:

```text
The argument 'Product.price(currency:)' must be defined as required in schema 'Pricing'. Arguments marked with @require are treated as non-required.
```

# Fix

Define the required argument `currency` on `Product.price` in the Pricing source schema. To make the argument optional everywhere, declare it as `String` in the Catalog source schema instead.

```graphql
# Source schema: Pricing
type Query {
  pricedProductById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  price(currency: String!): Float @shareable
}
```

# See also

- [Composition](../composition.md)
- [Specification: Field With Missing Required Arguments](https://graphql.github.io/graphql-federation-spec/draft/#sec-Field-With-Missing-Required-Arguments)
