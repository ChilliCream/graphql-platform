---
title: "REQUIRE_INVALID_SYNTAX"
description: "Composition reports REQUIRE_INVALID_SYNTAX when the field argument of a @require directive is not a valid field selection map."
---

The `field` argument of `@require` is a string that must parse as a field selection map. Composition reports this error when the string has a syntax error, such as a missing closing brace.

# Example

The selection `{ weight` of the Shipping source schema is missing its closing brace. The Products source schema defines `Product.weight`, and both source schemas define a lookup for `Product`.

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
  shippingCost(weight: Float @require(field: "{ weight")): Float
}
```

Composition reports:

```text
The @require directive on argument 'Product.shippingCost(weight:)' in schema 'Shipping' contains invalid syntax in the 'field' argument.
```

# Fix

Rewrite the string as a syntactically valid field selection map, here `"weight"`.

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
- [Specification: Require Invalid Syntax](https://graphql.github.io/graphql-federation-spec/draft/#sec-Require-Invalid-Syntax)
