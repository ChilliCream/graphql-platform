---
title: "POLICY_TRANSITIVE_REQUIREMENTS_MISSING"
description: "Composition reports POLICY_TRANSITIVE_REQUIREMENTS_MISSING when a field reads other fields through @require or the key of a lookup and does not declare all policy requirements of the fields it reads."
---

A field that reads other fields through `@require` or through the key of a lookup must declare every policy requirement of those fields: `@authenticated` when a dependency has it, and for `@requiresScopes` and `@policy` every alternative group of the field must contain an alternative group of the dependency, so `[["read", "pii"]]` covers `[["read"]]`. Composition compares the requirements after interface and type inheritance has been applied, and reports one error for each pair of field and dependency, listing the directives that are not covered. The error cannot be downgraded to a warning.

# Example

The Products source schema marks `Product.weight` with `@requiresScopes`. The Shipping source schema reads the weight through `@require` in `Product.deliveryCost` and declares no requirement.

```graphql
# Source schema: Products
type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  weight: Int! @requiresScopes(scopes: [["catalog:read"]])
}
```

```graphql
# Source schema: Shipping
type Query {
  shippableProductById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  deliveryCost(weight: Int! @require(field: "weight")): Int
}
```

Composition reports:

```text
The field 'Product.deliveryCost' depends on 'Product.weight' through 'Product.deliveryCost(weight:)' in schema 'Shipping', but does not declare all policy requirements of 'Product.weight'. Not covered: '@requiresScopes'.
```

# Fix

Declare the scopes of `Product.weight` on `Product.deliveryCost`. A group that contains more scopes, such as `[["catalog:read", "shipping:read"]]`, covers the group of the dependency as well. When the dependency is marked with `@authenticated`, add `@authenticated` to the field. When it is marked with `@policy`, declare a group of policies that contains a group of the dependency.

```graphql
# Source schema: Shipping
type Query {
  shippableProductById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  deliveryCost(weight: Int! @require(field: "weight")): Int
    @requiresScopes(scopes: [["catalog:read"]])
}
```

# Lookup keys

A lookup depends on the fields that its arguments select. When another source schema serves those fields, every other field of the type that the source schema of the lookup serves must declare their requirements. Fields marked with `@external`, `@internal` or overridden by `@override` do not count as served. Here the Accounts source schema protects `User.id`, and the lookup `userById` in Reviews takes `id`.

```graphql
# Source schema: Accounts
type Query {
  users: [User!]!
}

type User @key(fields: "id") {
  id: ID! @requiresScopes(scopes: [["accounts:read"]])
}
```

```graphql
# Source schema: Reviews
type Query {
  userById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  reviewCount: Int
}
```

```text
The field 'User.reviewCount' depends on 'User.id' through 'Query.userById' in schema 'Reviews', but does not declare all policy requirements of 'User.id'. Not covered: '@requiresScopes'.
```

Declare the scopes of `User.id` on `reviewCount`.

```graphql
# Source schema: Reviews
type Query {
  userById(id: ID!): User @lookup
}

type User @key(fields: "id") {
  id: ID!
  reviewCount: Int @requiresScopes(scopes: [["accounts:read"]])
}
```

# Context paths

A field that a context path of a `@require` selection map reaches counts as a dependency. Declare its requirements on the requiring field in the same way.

# See also

- [Authorization](../authentication-and-authorization.md#authorization)
