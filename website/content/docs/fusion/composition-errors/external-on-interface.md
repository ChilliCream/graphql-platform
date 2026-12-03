---
title: "EXTERNAL_ON_INTERFACE"
description: "Composition reports EXTERNAL_ON_INTERFACE when a field of an interface type is marked @external."
---

Composition reports this error for each field of an interface type that is marked with `@external`. Mark the fields of the implementing object types instead.

# Example

The Reviews source schema marks `Media.title` as `@external` and selects it with `@provides` on `Query.featured`. Both source schemas define `Book.title` as `@shareable`, and Catalog defines the lookup `mediaById`.

```graphql
# Source schema: Catalog
type Query {
  mediaById(id: ID!): Media @lookup
}

interface Media @key(fields: "id") {
  id: ID!
  title: String
}

type Book implements Media @key(fields: "id") {
  id: ID!
  title: String @shareable
}
```

```graphql
# Source schema: Reviews
type Query {
  featured: Media @provides(fields: "title")
}

interface Media @key(fields: "id") {
  id: ID!
  title: String @external
}

type Book implements Media @key(fields: "id") {
  id: ID!
  title: String @shareable
}
```

Composition reports:

```text
The interface field 'Media.title' in schema 'Reviews' must not be marked as external.
```

# Fix

Remove `@external` from the interface field and mark the field of the implementing object type instead. Here `Book.title` is `@external` instead of `@shareable`, and `@provides` selects it with the type condition `... on Book`.

```graphql
# Source schema: Reviews
type Query {
  featured: Media @provides(fields: "... on Book { title }")
}

interface Media @key(fields: "id") {
  id: ID!
  title: String
}

type Book implements Media @key(fields: "id") {
  id: ID!
  title: String @external
}
```

# See also

- [Contextual Field Availability](../field-ownership-and-sharing.md#contextual-field-availability)
- [Specification: External on Interface](https://graphql.github.io/graphql-federation-spec/draft/#sec-External-on-Interface)
