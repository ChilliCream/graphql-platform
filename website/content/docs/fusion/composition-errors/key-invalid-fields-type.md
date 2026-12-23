---
title: "KEY_INVALID_FIELDS_TYPE"
description: "Composition reports KEY_INVALID_FIELDS_TYPE when the fields argument of a @key directive is not a string."
---

The `fields` argument of `@key` holds a selection set, and the selection set is written as a string. Composition reports this error when the argument is given as another kind of value, such as an integer or a boolean.

# Example

The Accounts source schema passes the boolean `true` to the `fields` argument.

```graphql
# Source schema: Accounts
type Query {
  users: [User]
}

type User @key(fields: true) {
  id: ID!
  name: String
}
```

Composition reports:

```text
A @key directive on type 'User' in schema 'Accounts' must specify a string value for the 'fields' argument.
```

# Fix

Pass the selection set as a quoted string, here `"id"`.

```graphql
# Source schema: Accounts
type Query {
  users: [User]
}

type User @key(fields: "id") {
  id: ID!
  name: String
}
```

# See also

- [Entities and Lookups](../entities-and-lookups.md)
- [Specification: Key Invalid Fields Type](https://graphql.github.io/graphql-federation-spec/draft/#sec-Key-Invalid-Fields-Type)
