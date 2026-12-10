---
title: "NO_QUERIES"
description: "Composition reports NO_QUERIES when the merged query type has no accessible field."
---

Composition reports a merged `Query` type that has no field without `@inaccessible`.

# Example

The Accounts source schema and the Reviews source schema mark their only query fields as `@inaccessible`.

```graphql
# Source schema: Accounts
type Query {
  internalAccounts: [Account] @inaccessible
}

type Account {
  id: ID!
}
```

```graphql
# Source schema: Reviews
type Query {
  internalReviews: [Review] @inaccessible
}

type Review {
  id: ID!
}
```

Composition reports:

```text
The merged query type has no accessible fields.
```

# Fix

Remove `@inaccessible` from at least one query field, here `Query.internalAccounts` in the Accounts source schema.

```graphql
# Source schema: Accounts
type Query {
  internalAccounts: [Account]
}

type Account {
  id: ID!
}
```

# See also

- [Schema Exposure and Evolution](../schema-exposure-and-evolution.md)
- [Specification: No Queries](https://graphql.github.io/graphql-federation-spec/draft/#sec-No-Queries)
