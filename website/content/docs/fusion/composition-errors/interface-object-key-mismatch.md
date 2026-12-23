---
title: "INTERFACE_OBJECT_KEY_MISMATCH"
description: "Composition reports INTERFACE_OBJECT_KEY_MISMATCH when a key of an @interfaceObject stand-in does not match any key of the interface it stands in for."
---

An `@interfaceObject` stand-in must key on a key of the interface of the same name. Composition reports this error for each `@key` of the stand-in whose fields differ from the fields of every key of the interface. The order and the spacing of the fields do not matter, and a key that composition infers from a lookup that returns the interface counts as a key of the interface.

# Example

The Catalog source schema defines the interface `Media` with the key `id`. The stand-in in the Analytics source schema declares the key `upc`.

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
# Source schema: Analytics
type Query {
  mediaByUpc(upc: String!): Media @lookup @internal
}

type Media @interfaceObject @key(fields: "upc") {
  upc: String!
  views: Int!
}
```

Composition reports:

```text
The @interfaceObject stand-in 'Media' in schema 'Analytics' declares the key 'upc', which does not match any key declared on the interface it stands in for.
```

# Fix

Change the key of the stand-in to a key of the interface, here `id`, and change the lookup so that it takes the key fields.

```graphql
# Source schema: Analytics
type Query {
  mediaByKey(id: ID!): Media @lookup @internal
}

type Media @interfaceObject @key(fields: "id") {
  id: ID!
  views: Int!
}
```

# Interface without a key

Composition reports the same error for every key of the stand-in when the interface declares no key and no lookup returns the interface. Here `Media` in Catalog has no key and the only field that returns a type of it is `Query.books`.

```graphql
# Source schema: Catalog
type Query {
  books: [Book!]!
}

interface Media {
  id: ID!
  title: String!
}

type Book implements Media {
  id: ID!
  title: String!
}
```

Composition reports the message above for the key `id` of the stand-in in Analytics. Declare `@key(fields: "id")` on `Media` and on `Book` in Catalog.

# See also

- [Interface Objects](../interface-objects.md)
- [Specification: Interface Object Key Mismatch](https://graphql.github.io/graphql-federation-spec/draft/#sec-Interface-Object-Key-Mismatch)
