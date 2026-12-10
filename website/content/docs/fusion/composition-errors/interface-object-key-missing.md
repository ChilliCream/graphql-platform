---
title: "INTERFACE_OBJECT_KEY_MISSING"
description: "Composition reports INTERFACE_OBJECT_KEY_MISSING when an @interfaceObject stand-in declares no @key directive."
---

An `@interfaceObject` stand-in must declare at least one `@key`. Composition reports this error for each stand-in without a key. With the default settings, a key that composition infers from a lookup that returns the stand-in counts as declared.

# Example

The Catalog source schema defines the interface `Media`. The Reviews source schema defines the stand-in `Media` without a key and without a lookup.

```graphql
# Source schema: Catalog
type Query {
  mediaById(id: ID!): Media @lookup
}

interface Media @key(fields: "id") {
  id: ID!
  title: String!
}

type Book implements Media @key(fields: "id") {
  id: ID!
  title: String!
}
```

```graphql
# Source schema: Reviews
type Query {
  trendingMedia: [Media!]!
}

type Media @interfaceObject {
  id: ID!
  reviews: [String!]!
}
```

Composition reports:

```text
The @interfaceObject stand-in 'Media' in schema 'Reviews' must declare at least one @key directive.
```

# Fix

Add `@key(fields: "id")` to the stand-in, a key that the interface declares. A stand-in that contributes fields such as `reviews` also needs a lookup that returns it, so add the internal lookup `mediaByKey`. With only the key, composition reports [`UNSATISFIABLE_QUERY_PATH`](./unsatisfiable-query-path.md). Adding only the lookup is enough for this rule as well: composition infers the key `id` from its argument, and reports nothing.

```graphql
# Source schema: Reviews
type Query {
  trendingMedia: [Media!]!
  mediaByKey(id: ID!): Media @lookup @internal
}

type Media @interfaceObject @key(fields: "id") {
  id: ID!
  reviews: [String!]!
}
```

# See also

- [Interface Objects](../interface-objects.md)
- [Specification: Interface Object Key Missing](https://graphql.github.io/graphql-federation-spec/draft/#sec-Interface-Object-Key-Missing)
