---
title: "LOOKUP_MUST_HAVE_ARGUMENTS"
description: "Composition reports LOOKUP_MUST_HAVE_ARGUMENTS when a field annotated with @lookup declares no arguments."
---

A lookup resolves an entity by a key, and the key arrives as the arguments of the lookup field. Composition reports this error when a field annotated with `@lookup` declares no argument.

# Example

The Products source schema annotates `Query.product` with `@lookup`, but the field takes no argument.

```graphql
# Source schema: Products
type Query {
  product: Product @lookup
}

type Product {
  id: ID!
  name: String
}
```

Composition reports:

```text
The lookup field 'Query.product' in schema 'Products' must declare at least one argument.
```

# Fix

Declare the key of the entity as arguments of the field, here `id`. If the field is not meant to resolve an entity by a key, remove `@lookup` from it.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Product {
  id: ID!
  name: String
}
```

# See also

- [Entities and Lookups](../entities-and-lookups.md)
- [Specification: Lookup Must Have Arguments](https://graphql.github.io/graphql-federation-spec/draft/#sec-Lookup-Must-Have-Arguments)
