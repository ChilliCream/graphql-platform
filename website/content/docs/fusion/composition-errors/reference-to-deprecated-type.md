---
title: "REFERENCE_TO_DEPRECATED_TYPE"
description: "Composition reports REFERENCE_TO_DEPRECATED_TYPE when a field that is not deprecated returns an object type that is deprecated."
---

Merging propagates the `@deprecated` directive of an object type from every source schema that declares it, so the composed schema can pair a deprecated type with a field that no source schema deprecated. Composition reports each field that is not deprecated and returns a deprecated object type.

# Example

The Catalog source schema deprecates the object type `Vendor`. The Reviews source schema defines `Product.vendor` without a deprecation. Catalog exposes the type only through a deprecated field. Both source schemas mark `Vendor` as `@shareable`, and Reviews defines a lookup for `Product`.

```graphql
# Source schema: Catalog
type Query {
  productById(id: ID!): Product @lookup
  legacyVendors: [Vendor] @deprecated(reason: "Replaced by manufacturers.")
}

type Product @key(fields: "id") {
  id: ID!
  name: String
}

type Vendor @shareable @deprecated(reason: "Replaced by manufacturers.") {
  name: String
}
```

```graphql
# Source schema: Reviews
type Query {
  reviewById(id: ID!): Review @lookup
  reviewedProductById(id: ID!): Product @lookup
}

type Review @key(fields: "id") {
  id: ID!
}

type Product @key(fields: "id") {
  id: ID!
  vendor: Vendor
}

type Vendor @shareable {
  name: String
}
```

Composition reports:

```text
The merged field 'vendor' in type 'Product' cannot reference the deprecated type 'Vendor'. Either deprecate the field or change its return type.
```

# Fix

Deprecate the field in the Reviews source schema. To keep the field, remove `@deprecated` from `Vendor` in the Catalog source schema, or change the return type of the field to a type that is not deprecated.

```graphql
# Source schema: Reviews
type Query {
  reviewById(id: ID!): Review @lookup
  reviewedProductById(id: ID!): Product @lookup
}

type Review @key(fields: "id") {
  id: ID!
}

type Product @key(fields: "id") {
  id: ID!
  vendor: Vendor @deprecated(reason: "The type Vendor is deprecated.")
}

type Vendor @shareable {
  name: String
}
```

# See also

- [Schema Exposure and Evolution](../schema-exposure-and-evolution.md)
