---
title: "IS_INVALID_FIELDS"
description: "Composition reports IS_INVALID_FIELDS when the field selection map of an @is directive does not resolve against the entity."
---

The `field` argument of `@is` is a field selection map that names the field of the entity that the lookup argument receives. Composition validates the selection against the composed schema and reports this error when it selects a field that does not exist on the type or when the selected field does not match the type of the argument.

# Example

The Accounts source schema declares the argument `id` as `Int!`, but the selected field `User.id` is of type `ID!`.

```graphql
# Source schema: Accounts
type Query {
  userById(id: Int! @is(field: "id")): User @lookup
}

type User {
  id: ID!
  name: String
}
```

Composition reports:

```text
The @is directive on argument 'Query.userById(id:)' in schema 'Accounts' specifies an invalid field selection against the composed schema.
```

# Fix

Declare the argument with the type of the selected field, here `ID!`. If the selection names a field that does not exist on the entity, correct the selection instead. The field can also come from another source schema, because the selection is validated against the composed schema.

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
- [Specification: Is Invalid Fields](https://graphql.github.io/graphql-federation-spec/draft/#sec-Is-Invalid-Fields)
