---
title: "LOOKUP_RETURNS_NON_NULLABLE_TYPE"
description: "Composition reports the warning LOOKUP_RETURNS_NON_NULLABLE_TYPE when a field annotated with @lookup returns a non-null type."
---

A lookup returns `null` when no entity exists for the key. This diagnostic is a warning: composition succeeds and still reports it when a field annotated with `@lookup` returns a non-null type.

# Example

The Accounts source schema declares the return type of `Query.userById` as `User!`.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID!): User! @lookup
}

type User {
  id: ID!
  name: String
}
```

Composition reports:

```text
The lookup field 'Query.userById' in schema 'Accounts' should return a nullable type.
```

# Fix

Change the return type of the lookup field to the nullable `User`, so that a missing key results in `null` instead of an error.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID!): User @lookup
}

type User {
  id: ID!
  name: String
}
```

# See also

- [Entities and Lookups](../entities-and-lookups.md)
- [Specification: Lookup Returns Non-Nullable Type](https://graphql.github.io/graphql-federation-spec/draft/#sec-Lookup-Returns-Non-Nullable-Type)
