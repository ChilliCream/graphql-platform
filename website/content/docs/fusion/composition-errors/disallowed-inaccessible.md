---
title: "DISALLOWED_INACCESSIBLE"
description: "Composition reports DISALLOWED_INACCESSIBLE when a source schema marks a built-in scalar, an introspection type or one of its members, or an argument of a built-in directive as @inaccessible."
---

The built-in scalars, the introspection types with their fields and arguments, and the arguments of the built-in directives cannot be marked with `@inaccessible`. Composition reports each such element with a message that names the element and the source schema. There is one message each for a built-in scalar, an introspection type, a field of an introspection type, an argument of an introspection field, and an argument of a built-in directive such as `@skip(if:)`.

# Example

The Products source schema marks the built-in scalar `String` as `@inaccessible`.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  name: String
}

scalar String @inaccessible
```

Composition reports:

```text
The built-in scalar type 'String' in schema 'Products' is not accessible.
```

# Fix

Remove `@inaccessible` from the scalar `String`. For every other element, remove it from the element that the message names.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  name: String
}
```

# See also

- [Schema Exposure and Evolution](../schema-exposure-and-evolution.md)
- [Specification: Disallowed Inaccessible Elements](https://graphql.github.io/graphql-federation-spec/draft/#sec-Disallowed-Inaccessible-Elements)
