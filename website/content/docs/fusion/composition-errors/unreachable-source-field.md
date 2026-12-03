---
title: "UNREACHABLE_SOURCE_FIELD"
description: "Composition reports UNREACHABLE_SOURCE_FIELD when a source schema declares a field on a type that it cannot reach from its root types and no other source schema resolves the field."
---

A source schema can only resolve a field when it can reach the type of the field. Composition reports this error when a source schema declares a field on a type that it cannot reach from its root types, while clients reach the type in the composite schema through another source schema.

# Example

Clients reach `User` through `Query.users` of the Accounts source schema. The Reviews source schema declares `User.reviews`, but it has neither a lookup nor a field that returns `User`.

```graphql
# Source schema: Accounts
type Query {
  users: [User]
}

type User {
  id: ID! @shareable
  name: String
}
```

```graphql
# Source schema: Reviews
type Query {
  reviewCount: Int
}

type User {
  id: ID! @shareable
  reviews: [Review!]!
}

type Review {
  id: ID!
  body: String
}
```

Composition reports:

```text
The field 'User.reviews' in schema 'Reviews' cannot be resolved, because the type 'User' is not reachable from the root types of schema 'Reviews' and no other schema resolves the field.
```

# Fix

Add a lookup that returns `User` to the Reviews source schema, so that the gateway can enter it with the key of a user. Marking the lookup with `@internal` keeps it out of the composite schema. Both source schemas define `User.id` once the lookup exists, so both mark it as `@shareable`. Alternatively, add a field that returns the type to the root types of the source schema, or remove the field from it.

```graphql
# Source schema: Reviews
type Query {
  userById(id: ID!): User @lookup @internal
  reviewCount: Int
}

type User {
  id: ID! @shareable
  reviews: [Review!]!
}

type Review {
  id: ID!
  body: String
}
```

# Fields that composition does not report

An interface field counts as resolved when every reachable implementation resolves it. Fields of a type that clients cannot reach in the composite schema, such as an `@inaccessible` type, are removed without a diagnostic. A field coordinate listed under `satisfiability.ignoredNonAccessibleFields` in the `<schema>-settings.json` file of the source schema also silences this error.

# See also

- [Entities and Lookups](../entities-and-lookups.md)
