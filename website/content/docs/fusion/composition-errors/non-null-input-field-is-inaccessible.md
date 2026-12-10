---
title: "NON_NULL_INPUT_FIELD_IS_INACCESSIBLE"
description: "Composition reports NON_NULL_INPUT_FIELD_IS_INACCESSIBLE when a non-null input field of a source schema is not accessible in the composed schema."
---

Composition reports each non-null input field of a source schema that the composed input object type lacks or marks with `@inaccessible`. The composed input object type lacks a field that not every source schema defines.

# Example

The Catalog source schema defines the non-null field `BookFilter.age`. The Reviews source schema defines the field as nullable and marks it with `@inaccessible`.

```graphql
# Source schema: Catalog
type Query {
  books(filter: BookFilter): [Book]
}

type Book {
  id: ID!
}

input BookFilter {
  author: String!
  age: Int!
}
```

```graphql
# Source schema: Reviews
type Query {
  reviews(filter: BookFilter): [Review]
}

type Review {
  id: ID!
}

input BookFilter {
  author: String!
  age: Int @inaccessible
}
```

Composition reports:

```text
The non-null input field 'BookFilter.age' in schema 'Catalog' must be accessible in the composed schema.
```

# Fix

Make `BookFilter.age` nullable in the Catalog source schema. To keep the field required, define it as non-null and without `@inaccessible` in the Reviews source schema instead.

```graphql
# Source schema: Catalog
type Query {
  books(filter: BookFilter): [Book]
}

type Book {
  id: ID!
}

input BookFilter {
  author: String!
  age: Int
}
```

# See also

- [Schema Exposure and Evolution](../schema-exposure-and-evolution.md)
- [Specification: Non-Null Input Fields cannot be inaccessible](https://graphql.github.io/graphql-federation-spec/draft/#sec-Non-Null-Input-Fields-cannot-be-inaccessible)
