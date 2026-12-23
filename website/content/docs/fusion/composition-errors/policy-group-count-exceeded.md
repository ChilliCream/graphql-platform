---
title: "POLICY_GROUP_COUNT_EXCEEDED"
description: "Composition reports the warning POLICY_GROUP_COUNT_EXCEEDED when the merged @requiresScopes or @policy requirement of a member has more than 64 alternative groups."
---

`@requiresScopes` and `@policy` list alternative groups: the client must satisfy all names of at least one group, and when several source schemas declare a requirement for the same member, composition combines their groups into one merged requirement. This diagnostic is a warning: composition succeeds and reports it for each member whose merged scopes or policies requirement still has more than 64 groups after merging. The message says `policies` instead of `scopes` for `@policy`, and names a type instead of a field when the requirement is on a type.

# Example

The Accounts source schema declares nine alternative scope groups for `User.email` and the Reviews source schema declares eight. The merged requirement has 9 × 8 = 72 groups. Both source schemas mark the field with `@shareable`.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  email: String
    @shareable
    @requiresScopes(
      scopes: [
        ["admin"]
        ["support"]
        ["billing"]
        ["sales"]
        ["marketing"]
        ["analytics"]
        ["operations"]
        ["audit"]
        ["security"]
      ]
    )
}
```

```graphql
# Source schema: Reviews
type Query {
  reviewerById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  email: String
    @shareable
    @requiresScopes(
      scopes: [
        ["moderator"]
        ["editor"]
        ["curator"]
        ["partner"]
        ["staff"]
        ["auditor"]
        ["reviewer"]
        ["manager"]
      ]
    )
}
```

Composition reports:

```text
The merged 'scopes' requirement of 'User.email' has 72 alternative groups, which exceeds the threshold of 64.
```

# Fix

Reduce the number of alternatives that the source schemas declare. Accounts declares four groups instead of nine, so the merged requirement has 4 × 8 = 32 groups.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  email: String
    @shareable
    @requiresScopes(scopes: [["admin"], ["support"], ["billing"], ["sales"]])
}
```

# See also

- [Authorization](../authentication-and-authorization.md#authorization)
