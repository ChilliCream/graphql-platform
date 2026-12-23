---
title: "IMPLEMENT_WITHOUT_DEFAULT"
description: "Composition reports IMPLEMENT_WITHOUT_DEFAULT when a field is marked with @implement and no applicable default implementation exists for it."
---

`@implement` marks a field that replaces a default that an `@interfaceObject` stand-in projects onto the types that implement an interface. Composition reports this error for each field marked with `@implement` for which none of the interfaces of its type has a default of the same name. `@implement` on a field of an interface is always reported.

# Example

The Analytics source schema defines the stand-in `Media` with the default field `views`. The Catalog source schema marks `Book.viewCount` with `@implement`, and no interface of `Book` has a default called `viewCount`.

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
  viewCount: Int! @implement
}
```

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

Composition reports:

```text
The field 'Book.viewCount' is marked with @implement in schema 'Catalog', but no applicable default implementation exists for it.
```

# Fix

Rename the field to the name of the default it replaces, here `views`. If the field is not meant to replace a default, remove `@implement`. If Analytics should provide `viewCount` as a default, add the field to the stand-in `Media` there and keep `@implement`.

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
  views: Int! @implement
}
```

# See also

- [Interface Objects](../interface-objects.md)
