---
title: "REQUIRE_INVALID_FIELDS"
description: "Composition reports REQUIRE_INVALID_FIELDS when the field selection map of a @require directive does not resolve against the composed schema."
---

The `field` argument of `@require` is a field selection map that names the fields of the parent type that the argument receives. Composition validates the selection against the composed schema and reports this error when it does not resolve, for example when it selects a field that the type does not have, or when the source schema that declares the requirement serves a field that the map selects at its first level. The log entry lists each problem in its `errors` extension.

# Example

The Shipping source schema selects `mass`, but `Product` has no field of that name. The Products source schema defines `Product.weight`, and both source schemas define a lookup for `Product`.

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
  shippingCost(weight: Float @require(field: "mass")): Float
}
```

Composition reports:

```text
The @require directive on argument 'Product.shippingCost(weight:)' in schema 'Shipping' specifies an invalid field selection against the composed schema.
```

# Fix

Select an existing field of `Product`, here `weight`. The field can come from any source schema, because the selection is validated against the composed schema.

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

# Field served by the requiring source schema

The source schema that declares `@require` must not serve a field that the map selects at its first level. A source schema serves a field when it defines the field without `@external`. Here Products and Shipping both define `weight` and mark it `@shareable`, and Shipping selects it, so composition reports the same message for the argument:

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  weight: Float @shareable
}
```

```graphql
# Source schema: Shipping
type Query {
  shippableProductById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  weight: Float @shareable
  shippingCost(weight: Float @require(field: "weight")): Float
}
```

The entry then lists `The required field 'Product.weight' must not be served by the requiring source schema 'Shipping'.` in its `errors` extension. Mark the field `@external` in Shipping and let another source schema serve it, here Products:

```graphql
# Source schema: Shipping
type Query {
  shippableProductById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  weight: Float @external
  shippingCost(weight: Float @require(field: "weight")): Float
}
```

Alternatively, move `shippingCost` to a source schema that does not serve `weight`. A field below the first level of the map can come from the requiring source schema.

# Context paths

A context path in the map, such as `$userContext.userCurrency.isoCode`, is validated against the types that set the context in the source schema that declares `@require`. A path that selects a field these types do not have reports this error as well. The check for served fields does not apply to a context path.

# See also

- [Data Requirements](../data-requirements-and-mapping.md)
- [Specification: Require Invalid Fields](https://graphql.github.io/graphql-federation-spec/draft/#sec-Require-Invalid-Fields)
