---
title: "LOOKUP_RETURNS_LIST"
description: "Composition reports LOOKUP_RETURNS_LIST when a field annotated with @lookup returns a list."
---

A lookup maps a key to a single entity. Composition reports this error when a field annotated with `@lookup` returns a list, whether the list or its items are non-null or not.

# Example

The Accounts source schema annotates `Query.usersByIds`, which returns a list of users, with `@lookup`.

```graphql
# Source schema: Accounts
type Query {
  usersByIds(ids: [ID!]!): [User!] @lookup
}

type User {
  id: ID!
  name: String
}
```

Composition reports:

```text
The lookup field 'Query.usersByIds' in schema 'Accounts' must not return a list.
```

# Fix

Change the return type to a single nullable entity and take a single key, here `userById(id: ID!): User`. If the field is not meant to resolve an entity by a key, remove `@lookup` from it.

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
- [Specification: Lookup Returns List](https://graphql.github.io/graphql-federation-spec/draft/#sec-Lookup-Returns-List)
