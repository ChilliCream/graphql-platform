---
title: "EMPTY_MERGED_INPUT_OBJECT_TYPE"
description: "Composition reports EMPTY_MERGED_INPUT_OBJECT_TYPE when a merged input object type has no accessible field."
---

The merged input object type has the fields that every source schema defines. A field that is marked with `@inaccessible` in any source schema is removed from it as well. Composition reports an input object type that has no field left, unless the type itself is marked with `@inaccessible`. An optional field that one source schema defines and another lacks is also reported as the warning [`INPUT_FIELD_NOT_SHARED`](./input-field-not-shared.md), once for each source schema that lacks it.

# Example

The Catalog source schema hides `title` and the Reviews source schema hides `inStock`, so no field of `BookFilter` is accessible. Both source schemas define a lookup for `Book`.

```graphql
# Source schema: Catalog
type Query {
  bookById(id: ID!): Book @lookup
  books(filter: BookFilter): [Book]
}

type Book @key(fields: "id") {
  id: ID!
  title: String
}

input BookFilter {
  title: String @inaccessible
  inStock: Boolean
}
```

```graphql
# Source schema: Reviews
type Query {
  reviewedBookById(id: ID!): Book @lookup
  reviewedBooks(filter: BookFilter): [Book]
}

type Book @key(fields: "id") {
  id: ID!
}

input BookFilter {
  title: String
  inStock: Boolean @inaccessible
}
```

Composition reports:

```text
The merged input object type 'BookFilter' is empty.
```

# Fix

Remove `@inaccessible` from `inStock` in the Reviews source schema, so that the merged input object type has one accessible field. If no source schema needs the input object type, remove it together with the arguments that use it.

```graphql
# Source schema: Reviews
type Query {
  reviewedBookById(id: ID!): Book @lookup
  reviewedBooks(filter: BookFilter): [Book]
}

type Book @key(fields: "id") {
  id: ID!
}

input BookFilter {
  title: String
  inStock: Boolean
}
```

# See also

- [Schema Exposure and Evolution](../schema-exposure-and-evolution.md)
- [Specification: Empty Merged Input Object Type](https://graphql.github.io/graphql-federation-spec/draft/#sec-Empty-Merged-Input-Object-Type)
