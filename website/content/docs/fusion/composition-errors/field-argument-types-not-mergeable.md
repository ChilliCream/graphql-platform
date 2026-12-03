---
title: "FIELD_ARGUMENT_TYPES_NOT_MERGEABLE"
description: "Composition reports FIELD_ARGUMENT_TYPES_NOT_MERGEABLE when an argument of a field has a different type in two source schemas."
---

An argument of a field that more than one source schema defines must have the same named type and the same list structure in each of them. A difference in nullability alone is not reported.

# Example

The Catalog source schema declares the argument `width` of `Product.imageUrl` as `Int`, and the Media source schema declares it as `String`.

```graphql
# Source schema: Catalog
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  imageUrl(width: Int): String @shareable
}
```

```graphql
# Source schema: Media
type Query {
  productImagesById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  imageUrl(width: String): String @shareable
}
```

Composition reports:

```text
The argument 'Product.imageUrl(width:)' has a different type shape in schema 'Catalog' than it does in schema 'Media'.
```

# Fix

Change the type of the argument `width` in the Media source schema to `Int`. To use `String` instead, change it in the Catalog source schema.

```graphql
# Source schema: Media
type Query {
  productImagesById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  imageUrl(width: Int): String @shareable
}
```

# See also

- [Composition](../composition.md)
- [Specification: Field Argument Types Mergeable](https://graphql.github.io/graphql-federation-spec/draft/#sec-Field-Argument-Types-Mergeable)
