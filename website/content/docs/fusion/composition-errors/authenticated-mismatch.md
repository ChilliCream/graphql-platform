---
title: "AUTHENTICATED_MISMATCH"
description: "Composition reports the warning AUTHENTICATED_MISMATCH when an object, interface, enum or scalar type or a field is marked with @authenticated in some source schemas that define it and not in others."
---

`@authenticated` marks a type or a field as accessible only to an authenticated user. When the source schemas that define the same member disagree on the directive, the composed member requires authentication as soon as one of them marks it. This diagnostic is a warning: composition succeeds and reports it once for each field or type the source schemas disagree on.

# Example

The Accounts source schema marks `User.email` with `@authenticated`. The Reviews source schema defines the field without it. Both mark the field with `@shareable`.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  email: String @authenticated @shareable
}
```

```graphql
# Source schema: Reviews
type Query {
  reviewerById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  email: String @shareable
}
```

Composition reports:

```text
The member 'User.email' is marked with @authenticated in the source schemas 'Accounts' but not in the source schemas 'Reviews'. The composed member requires authentication.
```

# Fix

Add `@authenticated` to `User.email` in Reviews to make the requirement explicit in every source schema. If the field should be public, remove `@authenticated` from Accounts instead.

```graphql
# Source schema: Reviews
type Query {
  reviewerById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  email: String @authenticated @shareable
}
```

# See also

- [Authorization](../authentication-and-authorization.md#authorization)
