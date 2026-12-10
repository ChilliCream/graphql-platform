---
title: "INVALID_PROJECTED_FIELD_SHARING"
description: "Composition reports INVALID_PROJECTED_FIELD_SHARING when unrelated interfaces project a default field with the same name onto a type and not every contributing @interfaceObject declaration is marked @shareable."
---

An `@interfaceObject` stand-in projects its fields as defaults onto the types that implement the interface. When a type implements two interfaces that do not implement each other and the stand-ins of both define a default field with the same name, composition reports this error once for the conflict, not once for each implementing type, unless every contributing declaration is marked with `@shareable`.

# Example

The Catalog source schema defines the interfaces `PhysicalProduct` and `DigitalProduct` and the type `Chair`, which implements both. The PhysicalReviews and the DigitalReviews source schema each define a stand-in with the field `reviews`, and neither marks it as shareable. Both define `Review.rating` as shareable.

```graphql
# Source schema: Catalog
type Query {
  physicalProductById(id: ID!): PhysicalProduct @lookup
  digitalProductById(id: ID!): DigitalProduct @lookup
}

interface PhysicalProduct @key(fields: "id") {
  id: ID!
}

interface DigitalProduct @key(fields: "id") {
  id: ID!
}

type Chair implements PhysicalProduct & DigitalProduct @key(fields: "id") {
  id: ID!
}
```

```graphql
# Source schema: PhysicalReviews
type Query {
  physicalProductByKey(id: ID!): PhysicalProduct @lookup @internal
}

type PhysicalProduct @interfaceObject @key(fields: "id") {
  id: ID!
  reviews: [Review!]!
}

type Review {
  rating: Int! @shareable
}
```

```graphql
# Source schema: DigitalReviews
type Query {
  digitalProductByKey(id: ID!): DigitalProduct @lookup @internal
}

type DigitalProduct @interfaceObject @key(fields: "id") {
  id: ID!
  reviews: [Review!]!
}

type Review {
  rating: Int! @shareable
}
```

Composition reports:

```text
The default field 'reviews' on type 'Chair' is contributed by unrelated interfaces 'DigitalProduct', 'PhysicalProduct'; every contributing @interfaceObject declaration must be marked @shareable.
```

# Fix

Mark `reviews` with `@shareable` in both stand-ins. Do this only when the field has the same type and the same meaning in both source schemas. Otherwise remove the default from all but one of the stand-ins.

```graphql
# Source schema: PhysicalReviews
type Query {
  physicalProductByKey(id: ID!): PhysicalProduct @lookup @internal
}

type PhysicalProduct @interfaceObject @key(fields: "id") {
  id: ID!
  reviews: [Review!]! @shareable
}

type Review {
  rating: Int! @shareable
}
```

```graphql
# Source schema: DigitalReviews
type Query {
  digitalProductByKey(id: ID!): DigitalProduct @lookup @internal
}

type DigitalProduct @interfaceObject @key(fields: "id") {
  id: ID!
  reviews: [Review!]! @shareable
}

type Review {
  rating: Int! @shareable
}
```

# See also

- [Interface Objects](../interface-objects.md)
- [Specification: Invalid Projected Field Sharing](https://graphql.github.io/graphql-federation-spec/draft/#sec-Invalid-Projected-Field-Sharing)
