---
title: "KEY_INVALID_FIELDS"
description: "Composition reports KEY_INVALID_FIELDS when the fields argument of a @key directive selects fields that do not exist on the type."
---

The `fields` argument of `@key` must select fields of the entity. Composition validates the selection against the composed schema, so a field that another source schema defines on the type counts. It reports this error when a selected field exists in none of them.

# Example

The Products source schema builds the key of `Product` from `sku`, but `Product` has no such field.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "sku") {
  id: ID!
  name: String
}
```

Composition reports:

```text
A @key directive on type 'Product' in schema 'Products' specifies an invalid field selection against the composed schema.
```

# Fix

Either add the missing field to the type or correct the selection set. Here the key uses `id`, which `Product` defines.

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

# See also

- [Entities and Lookups](../entities-and-lookups.md)
- [Specification: Key Invalid Fields](https://graphql.github.io/graphql-federation-spec/draft/#sec-Key-Invalid-Fields)
