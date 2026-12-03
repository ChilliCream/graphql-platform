---
title: "KEY_INVALID_SYNTAX"
description: "Composition reports KEY_INVALID_SYNTAX when the fields argument of a @key directive is not a valid selection set."
---

The `fields` argument of `@key` is a string that must parse as a GraphQL selection set. Composition reports this error when the string has a syntax error, such as a missing closing brace.

# Example

The key of `Product` in the Products source schema selects `category { id` and is missing the closing brace.

```graphql
# Source schema: Products
type Query {
  productBySku(sku: String!): Product @lookup
}

type Product @key(fields: "sku category { id") {
  sku: String!
  category: Category!
}

type Category {
  id: ID!
}
```

Composition reports:

```text
A @key directive on type 'Product' in schema 'Products' contains invalid syntax in the 'fields' argument.
```

# Fix

Rewrite the string as a syntactically valid selection set. Here the closing brace is added.

```graphql
# Source schema: Products
type Query {
  productBySku(sku: String!): Product @lookup
}

type Product @key(fields: "sku category { id }") {
  sku: String!
  category: Category!
}

type Category {
  id: ID!
}
```

# See also

- [Entities and Lookups](../entities-and-lookups.md)
- [Specification: Key Invalid Syntax](https://graphql.github.io/graphql-federation-spec/draft/#sec-Key-Invalid-Syntax)
