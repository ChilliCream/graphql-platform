---
title: "REQUIRE_CONTEXT_NOT_SET"
description: "Composition reports REQUIRE_CONTEXT_NOT_SET when a @require directive reads a context that no type of its source schema sets."
---

Every context that the `field` argument of `@require` references with a context path must be set by `@context` on an object, interface or union type of the same source schema. Composition reports this error once for each referenced context that no type of the source schema sets, so an argument that reads several such contexts causes several entries. A type in another source schema does not set the context.

# Example

The Accounts source schema reads the context `userCtx`, but `User` sets the context `userContext`. `transactionById` is the internal lookup for `Transaction`.

```graphql
# Source schema: Accounts
type Query {
  me: User
  transactionById(id: ID!): Transaction @lookup @internal
}

type User @key(fields: "id") @context(name: "userContext") {
  id: ID!
  userCurrency: Currency!
  transactions: [Transaction!]!
}

type Currency {
  isoCode: String!
}

type Transaction @key(fields: "id") {
  id: ID!
  amount(
    currency: String! @require(field: "$userCtx.userCurrency.isoCode")
  ): Int!
}
```

Composition reports:

```text
The @require directive on argument 'Transaction.amount(currency:)' in schema 'Accounts' references the context 'userCtx', which is not set by any type in the schema.
```

# Fix

Use the name that `User` sets in the context path, here `userContext`. To keep the name of the path instead, change the name of the `@context` directive on `User` to `userCtx`, or add `@context(name: "userCtx")` to the type that provides the value, here `User`.

```graphql
# Source schema: Accounts
type Query {
  me: User
  transactionById(id: ID!): Transaction @lookup @internal
}

type User @key(fields: "id") @context(name: "userContext") {
  id: ID!
  userCurrency: Currency!
  transactions: [Transaction!]!
}

type Currency {
  isoCode: String!
}

type Transaction @key(fields: "id") {
  id: ID!
  amount(
    currency: String! @require(field: "$userContext.userCurrency.isoCode")
  ): Int!
}
```

# See also

- [Data Requirements](../data-requirements-and-mapping.md)
