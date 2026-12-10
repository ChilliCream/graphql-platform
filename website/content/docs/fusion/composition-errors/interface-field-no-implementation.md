---
title: "INTERFACE_FIELD_NO_IMPLEMENTATION"
description: "Composition reports INTERFACE_FIELD_NO_IMPLEMENTATION when a merged object type does not define a field of an interface that it implements."
---

Interfaces merge the fields of all source schemas, and a merged object type must define every accessible field of the interfaces it implements. Composition reports each field that the object type lacks.

# Example

The Accounts source schema defines the field `email` on the interface `Account`. The Reviews source schema defines `GuestAccount` as an implementation of `Account` without `email`.

```graphql
# Source schema: Accounts
type Query {
  accounts: [Account]
}

interface Account {
  id: ID!
  name: String!
  email: String
}

type RegisteredAccount implements Account {
  id: ID!
  name: String!
  email: String
}
```

```graphql
# Source schema: Reviews
type Query {
  guestAccounts: [GuestAccount]
}

interface Account {
  id: ID!
  name: String!
}

type GuestAccount implements Account {
  id: ID!
  name: String!
}
```

Composition reports:

```text
The merged object type 'GuestAccount' must implement the field 'email' on interface 'Account'.
```

# Fix

Add the field `email` to `GuestAccount` in the Reviews source schema. To keep the type without the field, stop implementing the interface `Account` in the Reviews source schema instead.

```graphql
# Source schema: Reviews
type Query {
  guestAccounts: [GuestAccount]
}

interface Account {
  id: ID!
  name: String!
}

type GuestAccount implements Account {
  id: ID!
  name: String!
  email: String
}
```

# See also

- [Composition](../composition.md)
- [Specification: Interface Field No Implementation](https://graphql.github.io/graphql-federation-spec/draft/#sec-Interface-Field-No-Implementation)
