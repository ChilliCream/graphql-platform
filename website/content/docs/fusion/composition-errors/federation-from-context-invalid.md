---
title: "FEDERATION_FROM_CONTEXT_INVALID"
description: "Composition reports FEDERATION_FROM_CONTEXT_INVALID when the field argument of a @fromContext directive is not a context name followed by one chain of fields."
---

`@fromContext(field: "...")` fills an argument with a value from a context. Composition translates the `field` value of every `@fromContext` of an Apollo Federation source schema into a context path, and reports this error once for every argument whose `field` value is not a string or cannot be translated. A valid value is a `$` and the context name, followed by a single chain of fields, with or without the braces of a selection set, or by inline fragments with a type condition that each hold a single chain of fields.

# Example

The `@fromContext` of the Billing source schema selects two fields of the context `userContext`.

```graphql
# Source schema: Billing
extend schema
  @link(
    url: "https://specs.apollo.dev/federation/v2.8"
    import: ["@key", "@context", "@fromContext"]
  )

type Query {
  me: User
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
  amountInUserCurrency(
    currencyCode: String
      @fromContext(field: "$userContext { userCurrency { isoCode } id }")
  ): Float!
}
```

Composition reports:

```text
The @fromContext directive on argument 'Transaction.amountInUserCurrency(currencyCode:)' in schema 'Billing' has an invalid 'field' value.
```

# Fix

Select one chain of fields: remove `id` from the selection.

```graphql
# Source schema: Billing
extend schema
  @link(
    url: "https://specs.apollo.dev/federation/v2.8"
    import: ["@key", "@context", "@fromContext"]
  )

type Query {
  me: User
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
  amountInUserCurrency(
    currencyCode: String
      @fromContext(field: "$userContext { userCurrency { isoCode } }")
  ): Float!
}
```

# Other invalid values

Composition reports the same message for these values of the example, among others:

- A value without the leading `$`: `userContext { userCurrency { isoCode } }`.
- A field with an alias: `$userContext { currency: userCurrency { isoCode } }`.
- A field with a directive: `$userContext { userCurrency @skip(if: true) { isoCode } }`.
- A fragment spread: `$userContext { ...CurrencyFields }`.
- A selection set that is not closed: `$userContext { userCurrency { isoCode }`.

# See also

- [Apollo Federation Connector](../connectors/apollofederation.md)
