---
title: "OVERRIDE_ON_INTERFACE"
description: "Composition reports OVERRIDE_ON_INTERFACE when a field of an interface type is annotated with the @override directive."
---

The `@override` directive moves the ownership of a field of an object type from one source schema to another. Interface fields are not resolved by a source schema themselves, so composition reports this error for every interface field that is annotated with `@override`.

# Example

The Products source schema takes over the name of a book from the Catalog source schema, but annotates the interface field `Product.name` instead of `Book.name`.

```graphql
# Source schema: Catalog
type Query {
  bookById(id: ID!): Book @lookup
}

type Book @key(fields: "id") {
  id: ID!
  name: String
}
```

```graphql
# Source schema: Products
type Query {
  products: [Product]
  bookById(id: ID!): Book @lookup @internal
}

interface Product {
  id: ID!
  name: String @override(from: "Catalog")
}

type Book implements Product @key(fields: "id") {
  id: ID!
  name: String
}
```

Composition reports:

```text
The interface field 'Product.name' in schema 'Products' must not be annotated with the @override directive.
```

# Fix

Move `@override` from the interface field to the field of the object type that implements the interface, here `Book.name`. To take over the field for more than one implementation, annotate the field of each object type.

```graphql
# Source schema: Products
type Query {
  products: [Product]
  bookById(id: ID!): Book @lookup @internal
}

interface Product {
  id: ID!
  name: String
}

type Book implements Product @key(fields: "id") {
  id: ID!
  name: String @override(from: "Catalog")
}
```

# See also

- [Migrating Field Ownership Between Subgraphs](../schema-exposure-and-evolution.md#migrating-field-ownership-between-subgraphs)
- [Specification: Override on Interface](https://graphql.github.io/graphql-federation-spec/draft/#sec-Override-on-Interface)
