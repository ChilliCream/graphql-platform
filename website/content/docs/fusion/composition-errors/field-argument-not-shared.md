---
title: "FIELD_ARGUMENT_NOT_SHARED"
description: "Composition reports the warning FIELD_ARGUMENT_NOT_SHARED when an optional argument of a field is not defined in every source schema that defines the field."
---

Field arguments are merged by intersection: the composite schema keeps an optional argument only when every source schema that defines the field defines it. This diagnostic is a warning: composition succeeds and reports it for each source schema that lacks an optional argument that another source schema defines. An argument marked with `@require` does not count as defined, and a required argument is reported as [`FIELD_WITH_MISSING_REQUIRED_ARGUMENT`](./field-with-missing-required-argument.md) instead.

# Example

The Catalog source schema defines the argument `format` on `Product.description`, and the Inventory source schema defines the field without it.

```graphql
# Source schema: Catalog
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  description(format: String): String @shareable
}
```

```graphql
# Source schema: Inventory
type Query {
  stockedProductById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  description: String @shareable
}
```

Composition reports:

```text
The argument 'Product.description(format:)' is not defined in schema 'Inventory' and is removed from the composite schema.
```

# Fix

Define the argument `format` on `Product.description` in the Inventory source schema. To remove the argument from the composite schema on purpose, remove it from the Catalog source schema instead.

```graphql
# Source schema: Inventory
type Query {
  stockedProductById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  description(format: String): String @shareable
}
```

# See also

- [Composition](../composition.md)
