---
title: "REFERENCE_TO_INACCESSIBLE_TYPE"
description: "Composition reports REFERENCE_TO_INACCESSIBLE_TYPE when an accessible field, argument or input field references a type that is marked as @inaccessible."
---

A field, an argument or an input field that is accessible in the composed schema cannot reference a type that is marked with `@inaccessible`. Composition reports each such reference with a message for its position: an output field, a field argument or an input field.

# Example

The Products source schema marks the type `Supplier` as `@inaccessible` while the accessible field `Product.supplier` returns it.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  supplier: Supplier!
}

type Supplier @inaccessible {
  name: String
}
```

Composition reports:

```text
The merged output field 'supplier' in type 'Product' cannot reference the inaccessible type 'Supplier'.
```

# Fix

Remove `@inaccessible` from the type `Supplier`. To keep the type hidden, mark the field `Product.supplier` with `@inaccessible` as well, or change its type to an accessible type.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  supplier: Supplier!
}

type Supplier {
  name: String
}
```

# Argument and input field references

For an argument and for an input field that reference an inaccessible input object type, the messages read:

```text
The merged field argument 'filter' on field 'Query.suppliers' cannot reference the inaccessible type 'SupplierFilter'.
The merged input field 'filter' in type 'ProductFilter' cannot reference the inaccessible type 'SupplierFilter'.
```

Fix them the same way: remove `@inaccessible` from the referenced type, or change the type of the argument or input field.

# See also

- [Schema Exposure and Evolution](../schema-exposure-and-evolution.md)
- [Specification: Reference to Inaccessible Type](https://graphql.github.io/graphql-federation-spec/draft/#sec-Reference-To-Inaccessible-Type)
