---
title: "INTERFACE_OBJECT_NO_INTERFACE"
description: "Composition reports INTERFACE_OBJECT_NO_INTERFACE when a type is declared as an @interfaceObject stand-in and no source schema defines the type name as an interface."
---

An `@interfaceObject` stand-in belongs to the interface of the same name, so at least one source schema must define that name as an interface. Composition reports this error once for each type name that has an `@interfaceObject` definition and no definition as an interface.

# Example

The Reviews source schema defines the stand-in `Media`. The Products source schema defines no interface called `Media`.

```graphql
# Source schema: Products
type Query {
  bookById(id: ID!): Book @lookup
}

type Book @key(fields: "id") {
  id: ID!
  title: String!
}
```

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

Composition reports:

```text
The type 'Media' is declared as an @interfaceObject stand-in, but no source schema defines 'Media' as an interface.
```

Composition also reports [`INTERFACE_OBJECT_KEY_MISMATCH`](./interface-object-key-mismatch.md) for the key of the stand-in: no source schema defines an interface whose keys it could match.

# Fix

Define the interface `Media` and its implementing types in the Products source schema. If `Media` is an ordinary type of Reviews and not a stand-in, remove `@interfaceObject` instead.

```graphql
# Source schema: Products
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

# See also

- [Interface Objects](../interface-objects.md)
- [Specification: Interface Object No Interface](https://graphql.github.io/graphql-federation-spec/draft/#sec-Interface-Object-No-Interface)
