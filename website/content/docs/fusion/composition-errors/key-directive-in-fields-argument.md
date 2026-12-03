---
title: "KEY_DIRECTIVE_IN_FIELDS_ARGUMENT"
description: "Composition reports KEY_DIRECTIVE_IN_FIELDS_ARGUMENT when the fields argument of a @key directive applies a directive to a selected field."
---

The `fields` argument of `@key` is a selection set that names the fields that identify the entity. Composition reports this error when a selected field carries a directive application, at any depth of the selection set.

# Example

The Accounts source schema applies `@lowercase` to `name` in the key of `User`.

```graphql
# Source schema: Accounts
directive @lowercase on FIELD_DEFINITION

type Query {
  userById(id: ID!): User @lookup
}

type User @key(fields: "id name @lowercase") {
  id: ID!
  name: String
}
```

Composition reports:

```text
A @key directive on type 'User' in schema 'Accounts' references field 'name', which must not include directive applications.
```

# Fix

Remove the directive application from the selection set. The key identifies the entity by the values of its fields as they are, so a directive has no place in it.

```graphql
# Source schema: Accounts
directive @lowercase on FIELD_DEFINITION

type Query {
  userById(id: ID!): User @lookup
}

type User @key(fields: "id name") {
  id: ID!
  name: String
}
```

# See also

- [Entities and Lookups](../entities-and-lookups.md)
- [Specification: Key Directive in Fields Argument](https://graphql.github.io/graphql-federation-spec/draft/#sec-Key-Directive-in-Fields-Argument)
