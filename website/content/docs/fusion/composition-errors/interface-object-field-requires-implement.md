---
title: "INTERFACE_OBJECT_FIELD_REQUIRES_IMPLEMENT"
description: "Composition reports INTERFACE_OBJECT_FIELD_REQUIRES_IMPLEMENT when a field replaces a default that an @interfaceObject stand-in contributes and is not marked with @implement."
---

A field that an `@interfaceObject` stand-in contributes to an interface is projected as a default onto every implementing type. A type that declares a field with the name of such a default must mark its declaration with `@implement`. Composition reports this error once for each interface and field, not once for each implementing type.

# Example

The Analytics source schema defines the stand-in `Media` with the default field `views`. The Catalog source schema declares `Book.views` without `@implement`.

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
  views: Int!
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
The field 'views' provided by schema 'Catalog' replaces the default implementation contributed to interface 'Media'. Mark it with @implement to keep this implementation, or remove it to adopt the default.
```

# Fix

Mark `Book.views` with `@implement` to keep the implementation of Catalog. To adopt the default of Analytics instead, remove the field from `Book`.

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

# Stand-ins of interfaces that implement each other

The rule also applies to a stand-in of an interface that implements another interface. When its field has the name of a default that the stand-in of the less specific interface contributes, the field needs `@implement` as well. Here `PhysicalProduct` implements `Product`, and both stand-ins in Analytics declare `weight`.

```graphql
# Source schema: Catalog
type Query {
  productById(id: ID!): Product @lookup
}

interface Product @key(fields: "id") {
  id: ID!
  name: String!
}

interface PhysicalProduct implements Product @key(fields: "id") {
  id: ID!
  name: String!
}

type Chair implements PhysicalProduct & Product @key(fields: "id") {
  id: ID!
  name: String!
}
```

```graphql
# Source schema: Analytics
type Query {
  productByKey(id: ID!): Product @lookup @internal
  physicalProductByKey(id: ID!): PhysicalProduct @lookup @internal
}

type Product @interfaceObject @key(fields: "id") {
  id: ID!
  weight: Float!
}

type PhysicalProduct @interfaceObject @key(fields: "id") {
  id: ID!
  weight: Float!
}
```

Composition reports:

```text
The field 'weight' provided by schema 'Analytics' replaces the default implementation contributed to interface 'Product'. Mark it with @implement to keep this implementation, or remove it to adopt the default.
```

Mark `weight` of the stand-in `PhysicalProduct` with `@implement`, or remove the field from it.

```graphql
# Source schema: Analytics
type Query {
  productByKey(id: ID!): Product @lookup @internal
  physicalProductByKey(id: ID!): PhysicalProduct @lookup @internal
}

type Product @interfaceObject @key(fields: "id") {
  id: ID!
  weight: Float!
}

type PhysicalProduct @interfaceObject @key(fields: "id") {
  id: ID!
  weight: Float! @implement
}
```

# See also

- [Interface Objects](../interface-objects.md)
