---
title: "CONTEXT_NAME_INVALID"
description: "Composition reports CONTEXT_NAME_INVALID when the name of a @context directive does not start with a letter or contains a character other than letters and digits."
---

The `name` argument of `@context` on an object, interface or union type must start with an ASCII letter and contain only ASCII letters and digits. Composition reports this error for each `@context` directive with another name, including an empty name.

# Example

The Accounts source schema names the context of `User` `user_context`, which contains an underscore. `userById` is the internal lookup for `User`.

```graphql
# Source schema: Accounts
type Query {
  me: User
  userById(id: ID!): User @lookup @internal
}

type User @key(fields: "id") @context(name: "user_context") {
  id: ID!
  name: String!
}
```

Composition reports:

```text
The @context directive on type 'User' in schema 'Accounts' has the invalid name 'user_context'. A context name must start with a letter and contain only letters and digits.
```

# Fix

Rename the context to a name of letters and digits, here `userContext`. A `@require` directive that reads the context through a context path must use the new name as well.

```graphql
# Source schema: Accounts
type Query {
  me: User
  userById(id: ID!): User @lookup @internal
}

type User @key(fields: "id") @context(name: "userContext") {
  id: ID!
  name: String!
}
```

# See also

- [Directive Reference: @context](../directives-reference.md#context)
