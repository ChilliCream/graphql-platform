---
title: "REQUIRE_INVALID_FIELD_TYPE"
description: "Composition reports REQUIRE_INVALID_FIELD_TYPE when the field argument of a @require directive is not a string."
---

The `field` argument of `@require` holds a field selection map, and the selection map is written as a string. Composition reports this error when the argument is given as another kind of value, such as an integer or a boolean.

# Example

The Shipping source schema passes the integer `123` to the `field` argument. The Products source schema defines `Product.weight`, and both source schemas define a lookup for `Product`.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  weight: Float
}
```

```graphql
# Source schema: Shipping
type Query {
  shippableProductById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  shippingCost(weight: Float @require(field: 123)): Float
}
```

Composition reports:

```text
The @require directive on argument 'Product.shippingCost(weight:)' in schema 'Shipping' must specify a string value for the 'field' argument.
```

# Fix

Pass the selection as a quoted string, here `"weight"`.

```graphql
# Source schema: Shipping
type Query {
  shippableProductById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  shippingCost(weight: Float @require(field: "weight")): Float
}
```

# See also

- [Data Requirements](../data-requirements-and-mapping.md)
- [Specification: Require Invalid Fields Type](https://graphql.github.io/graphql-federation-spec/draft/#sec-Require-Invalid-Fields-Type)
