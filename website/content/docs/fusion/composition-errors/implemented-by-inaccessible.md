---
title: "IMPLEMENTED_BY_INACCESSIBLE"
description: "Composition reports IMPLEMENTED_BY_INACCESSIBLE when a field that implements an accessible interface field is marked as @inaccessible."
---

A field of an object or interface type cannot be marked with `@inaccessible` when it implements an accessible field of an accessible interface. Composition reports each such field. A type that is itself `@inaccessible` is not checked.

# Example

The Accounts source schema hides `User.id`, which implements the accessible field `Node.id`.

```graphql
# Source schema: Accounts
type Query {
  node(id: ID!): Node
  users: [User]
}

interface Node {
  id: ID!
  name: String
}

type User implements Node {
  id: ID! @inaccessible
  name: String
}
```

Composition reports:

```text
The field 'User.id' implementing interface field 'Node.id' is inaccessible in the composed schema.
```

# Fix

Remove `@inaccessible` from `User.id`. To hide the field, mark `Node.id` with `@inaccessible` as well.

```graphql
# Source schema: Accounts
type Query {
  node(id: ID!): Node
  users: [User]
}

interface Node {
  id: ID!
  name: String
}

type User implements Node {
  id: ID!
  name: String
}
```

# See also

- [Schema Exposure and Evolution](../schema-exposure-and-evolution.md)
- [Specification: Implemented by Inaccessible](https://graphql.github.io/graphql-federation-spec/draft/#sec-Implemented-by-Inaccessible)
