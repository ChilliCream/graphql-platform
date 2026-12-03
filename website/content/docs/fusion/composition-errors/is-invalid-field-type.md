---
title: "IS_INVALID_FIELD_TYPE"
description: "Composition reports IS_INVALID_FIELD_TYPE when the field argument of an @is directive is not a string."
---

The `field` argument of `@is` holds a field selection map, and the selection map is written as a string. Composition reports this error when the argument is given as another kind of value, such as an integer or a boolean.

# Example

The Accounts source schema passes the integer `123` to the `field` argument.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID! @is(field: 123)): User @lookup
}

type User {
  id: ID!
  name: String
}
```

Composition reports:

```text
The @is directive on argument 'Query.userById(id:)' in schema 'Accounts' must specify a string value for the 'field' argument.
```

# Fix

Pass the selection as a quoted string, here `"id"`.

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
- [Specification: Is Invalid Field Type](https://graphql.github.io/graphql-federation-spec/draft/#sec-Is-Invalid-Field-Type)
