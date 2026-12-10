---
title: "IS_INVALID_SYNTAX"
description: "Composition reports IS_INVALID_SYNTAX when the field argument of an @is directive is not a valid field selection map."
---

The `field` argument of `@is` is a string that must parse as a field selection map. Composition reports this error when the string has a syntax error, such as a missing closing brace.

# Example

The selection `{ id` of the Accounts source schema is missing its closing brace.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID! @is(field: "{ id")): User @lookup
}

type User {
  id: ID!
  name: String
}
```

Composition reports:

```text
The @is directive on argument 'Query.userById(id:)' in schema 'Accounts' contains invalid syntax in the 'field' argument.
```

# Fix

Rewrite the string as a syntactically valid field selection map, here `"id"`.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID! @is(field: "id")): User @lookup
}

type User {
  id: ID!
  name: String
}
```

# See also

- [Entities and Lookups](../entities-and-lookups.md)
- [Specification: Is Invalid Syntax](https://graphql.github.io/graphql-federation-spec/draft/#sec-Is-Invalid-Syntax)
