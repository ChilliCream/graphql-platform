---
title: "CONTEXT_ON_INTERFACE_OBJECT"
description: "Composition reports CONTEXT_ON_INTERFACE_OBJECT when an object type that is annotated with @interfaceObject is also annotated with @context."
---

An object type that is annotated with `@interfaceObject` must not be annotated with `@context`. Composition reports this error for each `@context` directive on such a type.

# Example

The Reviews source schema marks `Media` with `@interfaceObject` and `@context`. The Products source schema defines the interface `Media`. Both source schemas define a lookup for it.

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

```graphql
# Source schema: Reviews
type Query {
  reviewedMediaById(id: ID!): Media @lookup
}

type Media @key(fields: "id") @interfaceObject @context(name: "media") {
  id: ID!
  reviews: [Review!]!
}

type Review {
  body: String!
}
```

Composition reports:

```text
The type 'Media' in schema 'Reviews' is annotated with @interfaceObject and must not be annotated with @context.
```

# Fix

Remove `@context` from `Media` in Reviews. To provide a context for the media, declare `@context` on the interface `Media` in Products instead.

```graphql
# Source schema: Reviews
type Query {
  reviewedMediaById(id: ID!): Media @lookup
}

type Media @key(fields: "id") @interfaceObject {
  id: ID!
  reviews: [Review!]!
}

type Review {
  body: String!
}
```

# See also

- [Directive Reference: @context](../directives-reference.md#context)
