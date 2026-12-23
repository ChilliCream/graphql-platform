---
title: "INVALID_POLICY_DIRECTIVE_ARGUMENT"
description: "Composition reports INVALID_POLICY_DIRECTIVE_ARGUMENT when the scopes argument of @requiresScopes or the policies argument of @policy is missing, null or not a valid list of requirements."
---

`@requiresScopes(scopes:)` requires the client to be granted all scopes of at least one group of scopes. `@policy(policies:)` requires the client to satisfy all policies of at least one group of policies. Composition checks the argument on fields and on object, interface, enum and scalar types, and reports this error for each argument that is missing, `null`, not a string or a list, an empty list such as `[]`, a list with an empty group such as `[[]]`, or a list with a blank string. The message shows the value of the argument in quotes, and ends with `but is missing` when the argument is missing.

# Example

The Accounts source schema declares an empty list of scopes for `User.email` and an empty group of policies for `User.phone`.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  email: String @requiresScopes(scopes: [])
  phone: String @policy(policies: [[]])
}
```

Composition reports:

```text
The 'scopes' argument of the '@requiresScopes' directive on 'User.email' in schema 'Accounts' must be a non-blank string or a non-empty list of non-blank strings and non-empty lists of non-blank strings, but has the value '[]'.
The 'policies' argument of the '@policy' directive on 'User.phone' in schema 'Accounts' must be a non-blank string or a non-empty list of non-blank strings and non-empty lists of non-blank strings, but has the value '[[]]'.
```

# Fix

Give each argument at least one group with at least one non-blank name, such as `[["email:read"]]`. The argument also accepts a single string such as `"email:read"`, a list of alternatives such as `["email:read", "email:write"]`, and a list of groups such as `[["email:read", "email:write"]]`.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  email: String @requiresScopes(scopes: [["email:read"]])
  phone: String @policy(policies: [["phone-access"]])
}
```

# See also

- [Authorization](../authentication-and-authorization.md#authorization)
