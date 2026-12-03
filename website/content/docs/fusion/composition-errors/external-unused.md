---
title: "EXTERNAL_UNUSED"
description: "Composition reports EXTERNAL_UNUSED when an @external field is not referenced by a @provides directive or an @require field selection map of its source schema."
---

An `@external` field must be selected by a `@provides` directive or referenced by a `@require` field selection map of the source schema that declares it. Composition reports this error for each external field that neither references, and a `@provides` selection through an interface does not reference the external fields of the implementing types. Composition removes an external field that no `@provides` selection or `@require` map references before it validates, and reports the field with this error only when the merger setting `removeUnreferencedDefinitions` is `false` or when the selection goes through an interface.

# Example

The Reviews source schema marks `Product.name` as `@external` and selects `name` through the interface `Item` on `Review.item`, which does not reference `Product.name`. Both source schemas define the interface `Item` that `Product` implements.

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

Composition also reports `PROVIDES_FIELDS_MISSING_EXTERNAL` for `Item.name`, which the same selection references without `@external`.

# Fix

Select the field with a type condition on the implementing type, here `... on Product { name }`. If Reviews resolves `Product.name` itself, remove `@external` and the `@provides` directive and mark the field `@shareable` in Products and Reviews instead.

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

# See also

- [Contextual Field Availability](../field-ownership-and-sharing.md#contextual-field-availability)
- [Specification: External Unused](https://graphql.github.io/graphql-federation-spec/draft/#sec-External-Unused)
