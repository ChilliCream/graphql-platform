---
title: "OVERRIDE_FROM_SELF"
description: "Composition reports OVERRIDE_FROM_SELF when the from argument of an @override directive names the source schema that declares the directive."
---

The `@override` directive moves the ownership of a field to the source schema that declares it, and its `from` argument names the source schema that owned the field before. A source schema cannot take over a field from itself, so composition reports this error when `from` names the source schema that declares the directive.

# Example

The Inventory source schema takes over `Product.inStock` from the Products source schema, but its `@override` directive names Inventory in `from`.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  name: String
  inStock: Boolean
}
```

```graphql
# Source schema: Inventory
type Query {
  productInventoryById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  inStock: Boolean @override(from: "Inventory")
}
```

Composition reports:

```text
The @override directive on field 'Product.inStock' in schema 'Inventory' must not reference the same schema.
```

# Fix

Set `from` to the name of the source schema the field is taken from, here Products. Products can keep its definition of `Product.inStock` until the migration is complete, because `@override` decides which source schema resolves the field.

```graphql
# Source schema: Inventory
type Query {
  productInventoryById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  inStock: Boolean @override(from: "Products")
}
```

# See also

- [Migrating Field Ownership Between Subgraphs](../schema-exposure-and-evolution.md#migrating-field-ownership-between-subgraphs)
- [Specification: Override from Self](https://graphql.github.io/graphql-federation-spec/draft/#sec-Override-from-Self)
