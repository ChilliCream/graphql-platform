---
title: "IS_INVALID_USAGE"
description: "Composition reports IS_INVALID_USAGE when an @is directive is applied to an argument of a field that is not a lookup."
---

The `@is` directive maps an argument of a lookup to a field of the entity that the lookup returns. Composition reports this error when `@is` is applied to an argument of a field that is not annotated with `@lookup`.

# Example

The argument `id` of `Query.userById` in the Accounts source schema carries `@is`, but the field is not a lookup.

```graphql
# Source schema: Accounts
type Query {
  userById(id: ID! @is(field: "id")): User
}

type User {
  id: ID!
  name: String
}
```

Composition reports:

```text
The @is directive on argument 'Query.userById(id:)' in schema 'Accounts' is invalid because the declaring field is not a lookup field.
```

# Fix

Annotate the declaring field with `@lookup`. If the field is not meant to be a lookup, remove `@is` from its argument instead.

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
- [Specification: Is Invalid Usage](https://graphql.github.io/graphql-federation-spec/draft/#sec-Is-Invalid-Usage)
