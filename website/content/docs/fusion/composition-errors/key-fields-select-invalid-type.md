---
title: "KEY_FIELDS_SELECT_INVALID_TYPE"
description: "Composition reports KEY_FIELDS_SELECT_INVALID_TYPE when the fields argument of a @key directive selects a field of a list, interface or union type."
---

A key identifies an entity by values that compare for equality, so its fields must resolve to scalar, enum or object types. Composition reports this error when the selection set of a `@key` directive contains a field that is a list, an interface or a union, at any depth of the selection set.

# Example

The Products source schema builds the key of `Product` from `tags`, which is a list.

```graphql
# Source schema: Products
type Query {
  productBySku(sku: String!): Product @lookup
}

type Product @key(fields: "tags") {
  sku: String!
  tags: [String!]!
}
```

Composition reports:

```text
A @key directive on type 'Product' in schema 'Products' references field 'Product.tags', which must not be a list, interface, or union type.
```

# Fix

Pick a different field for the key, or model the key as a scalar identifier. Here the key uses `sku`, which identifies a product on its own.

```graphql
# Source schema: Products
type Query {
  productBySku(sku: String!): Product @lookup
}

type Product @key(fields: "sku") {
  sku: String!
  tags: [String!]!
}
```

# See also

- [Entities and Lookups](../entities-and-lookups.md)
- [Specification: Key Fields Select Invalid Type](https://graphql.github.io/graphql-federation-spec/draft/#sec-Key-Fields-Select-Invalid-Type)
