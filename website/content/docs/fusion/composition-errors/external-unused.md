---
title: "EXTERNAL_UNUSED"
description: "Composition reports EXTERNAL_UNUSED when an @external field is not referenced by a @provides directive or an @require field selection map of its source schema."
---

An `@external` field must be selected by a `@provides` directive or referenced by a `@require` field selection map of the source schema that declares it. Composition reports this error for each external field that neither references. Unless the merger setting `removeUnreferencedDefinitions` is `false`, composition removes an external field that no `@provides` directive or `@require` map selects before it validates.

# Example

The Reviews source schema marks `Product.name` as `@external` and selects `name` through the interface `Item` on `Review.item`. The selection keeps `Product.name` from being removed, but does not reference it. Both source schemas define the interface `Item` that `Product` implements.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

interface Item {
  id: ID!
  name: String
}

type Product implements Item @key(fields: "id") {
  id: ID!
  name: String
}
```

```graphql
# Source schema: Reviews
type Query {
  reviewById(id: ID!): Review @lookup
}

type Review @key(fields: "id") {
  id: ID!
  item: Item @provides(fields: "name")
}

interface Item {
  id: ID!
  name: String
}

type Product implements Item @key(fields: "id") {
  id: ID!
  name: String @external
}
```

Composition reports:

```text
The external field 'Product.name' in schema 'Reviews' is not referenced by a @provides directive in the schema.
```

Composition also reports [`PROVIDES_FIELDS_MISSING_EXTERNAL`](./provides-fields-missing-external.md) for `Item.name`, which the same selection references without `@external`.

# Fix

Select the field with a type condition on the implementing type, here `... on Product { name }`. If Reviews resolves `Product.name` itself, remove `@external` and the `@provides` directive and mark the field `@shareable` in Products and Reviews instead. If Reviews does not provide the name at all, remove the `@provides` directive and remove `name` from `Item` and `Product` in Reviews.

```graphql
# Source schema: Reviews
type Query {
  reviewById(id: ID!): Review @lookup
}

type Review @key(fields: "id") {
  id: ID!
  item: Item @provides(fields: "... on Product { name }")
}

interface Item {
  id: ID!
  name: String
}

type Product implements Item @key(fields: "id") {
  id: ID!
  name: String @external
}
```

# Unreferenced external fields

When the merger setting `removeUnreferencedDefinitions` is `false`, composition keeps an `@external` field that nothing in its source schema references and reports it with this code. Remove the field from the source schema, or select it in a `@provides` directive.

# See also

- [Contextual Field Availability](../field-ownership-and-sharing.md#contextual-field-availability)
- [Specification: External Unused](https://graphql.github.io/graphql-federation-spec/draft/#sec-External-Unused)
