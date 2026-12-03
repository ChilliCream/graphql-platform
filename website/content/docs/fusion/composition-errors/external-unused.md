---
title: "EXTERNAL_UNUSED"
description: "Composition reports EXTERNAL_UNUSED when an @external field is not referenced by a @provides directive or an @require field selection map of its source schema."
---

An `@external` field must be referenced by a `@provides` selection or by an `@require` field selection map of the source schema that declares it. Composition reports this error for each external field that nothing references. Composition removes unreferenced external fields before it validates the source schemas, so it reports this error only when the merger setting `removeUnreferencedDefinitions` is `false`.

# Example

With the following composition settings, the Reviews source schema declares `Product.name` as `@external` and nothing in Reviews selects the field.

```json
{
  "merger": {
    "removeUnreferencedDefinitions": false
  }
}
```

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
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
  product: Product
}

type Product @key(fields: "id") {
  id: ID!
  name: String @external
}
```

Composition reports:

```text
The external field 'Product.name' in schema 'Reviews' is not referenced by a @provides directive in the schema.
```

# Fix

Select the field with `@provides`, here on `Review.product`. If Reviews does not need the field, remove the external declaration instead.

```graphql
# Source schema: Reviews
type Query {
  reviewById(id: ID!): Review @lookup
}

type Review @key(fields: "id") {
  id: ID!
  product: Product @provides(fields: "name")
}

type Product @key(fields: "id") {
  id: ID!
  name: String @external
}
```

# See also

- [Contextual Field Availability](../field-ownership-and-sharing.md#contextual-field-availability)
- [Specification: External Unused](https://graphql.github.io/graphql-federation-spec/draft/#sec-External-Unused)
