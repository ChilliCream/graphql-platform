---
title: "KEY_INVALID_ARGUMENTS"
description: "Composition reports KEY_INVALID_ARGUMENTS when the fields argument of a @key directive supplies invalid arguments to a selected field."
---

A field in the selection set of a `@key` directive can receive constant arguments. Composition reports this error when an argument does not exist on the field, when its value does not match the type of the argument, when a required argument is not supplied, or when its value is a variable instead of a constant.

# Example

The Products source schema supplies `language` to `Product.slug` in the key, but the field declares the argument `locale`.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id slug(language: \"en\")") {
  id: ID!
  slug(locale: String): String
}
```

Composition reports:

```text
A @key directive on type 'Product' in schema 'Products' specifies invalid arguments. The argument 'language' does not exist on field 'Product.slug'.
```

# Fix

Correct the arguments in the selection set so that each one exists on the field, matches its type, and is a constant. Supply every required argument. Here the key uses `locale`.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id slug(locale: \"en\")") {
  id: ID!
  slug(locale: String): String
}
```

# See also

- [Entities and Lookups](../entities-and-lookups.md)
