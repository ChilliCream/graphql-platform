---
title: "REQUIRE_CONTEXT_ON_INTERFACE"
description: "Composition reports REQUIRE_CONTEXT_ON_INTERFACE when an argument of an interface field, or of a field that implements an interface field, reads from a context."
---

An argument whose `@require` field selection map contains a context path must not belong to a field of an interface type, nor to a field of an object type that has the name of a field of an interface the object type implements. Composition reports this error for each such argument.

# Example

The Accounts source schema declares `Product.price`, which implements `Priced.price`, with an argument that reads the context `userContext`, which `User` sets. `productById` is the internal lookup for `Product`.

```graphql
# Source schema: Accounts
type Query {
  me: User
  productById(id: ID!): Product @lookup @internal
}

type User @key(fields: "id") @context(name: "userContext") {
  id: ID!
  userCurrency: Currency!
  products: [Product!]!
}

type Currency {
  isoCode: String!
}

interface Priced {
  price: Float
}

type Product implements Priced @key(fields: "id") {
  id: ID!
  price(
    currency: String @require(field: "$userContext.userCurrency.isoCode")
  ): Float
}
```

Composition reports:

```text
The @require directive on argument 'Product.price(currency:)' in schema 'Accounts' contains a context path, which is not allowed on an interface field or on a field that implements an interface field.
```

# Fix

Move the context requirement to a field that no interface declares, here the new field `priceInUserCurrency`, and remove the argument from `Product.price`. To drop the requirement, only remove the argument. To keep the requirement on `price`, replace the context path with a path to a field of `Product` that another source schema serves, such as `currencyCode`.

```graphql
# Source schema: Accounts
type Query {
  me: User
  productById(id: ID!): Product @lookup @internal
}

type User @key(fields: "id") @context(name: "userContext") {
  id: ID!
  userCurrency: Currency!
  products: [Product!]!
}

type Currency {
  isoCode: String!
}

interface Priced {
  price: Float
}

type Product implements Priced @key(fields: "id") {
  id: ID!
  price: Float
  priceInUserCurrency(
    currency: String @require(field: "$userContext.userCurrency.isoCode")
  ): Float
}
```

# See also

- [Data Requirements](../data-requirements-and-mapping.md)
