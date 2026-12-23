---
title: "REQUIRE_CONTEXT_DEFAULT_VALUE"
description: "Composition reports REQUIRE_CONTEXT_DEFAULT_VALUE when an argument that reads from a context has a default value."
---

An argument whose `@require` field selection map contains a context path must not declare a default value. Composition reports this error for each such argument.

# Example

The Accounts source schema gives the argument `Transaction.amount(currency:)` the default value `"USD"` and fills it from the context `userContext`, which `User` sets. `transactionById` is the internal lookup for `Transaction`.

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
    currency: String! = "USD"
      @require(field: "$userContext.userCurrency.isoCode")
  ): Int!
}
```

Composition reports:

```text
The argument 'Transaction.amount(currency:)' in schema 'Accounts' reads from a context and must not have a default value.
```

# Fix

Remove the default value from the argument.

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
