---
title: "INVALID_SHAREABLE_USAGE"
description: "Composition reports INVALID_SHAREABLE_USAGE when a field of an interface type is marked as shareable."
---

The `@shareable` directive declares that more than one source schema resolves a field of an object type. It is valid only on fields of object types and on object types themselves, so composition reports this error for every interface field that is marked with `@shareable`.

# Example

The Products source schema marks the interface field `Product.name` as shareable.

```graphql
# Source schema: Products
type Query {
  products: [Product]
}

interface Product {
  id: ID!
  name: String @shareable
}

type Book implements Product {
  id: ID!
  name: String
}
```

Composition reports:

```text
The field 'Product.name' in schema 'Products' must not be marked as shareable.
```

# Fix

Remove `@shareable` from the interface field. If more than one source schema resolves the name of a book, mark the field `Book.name` with `@shareable` in each of them instead, because sharing is declared on the fields of the object types that implement the interface.

```graphql
# Source schema: Products
type Query {
  products: [Product]
}

interface Product {
  id: ID!
  name: String
}

type Book implements Product {
  id: ID!
  name: String
}
```

# See also

- [Field Ownership](../field-ownership-and-sharing.md)
- [Specification: Invalid Shareable Usage](https://graphql.github.io/graphql-federation-spec/draft/#sec-Invalid-Shareable-Usage)
