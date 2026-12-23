---
title: "EMPTY_MERGED_UNION_TYPE"
description: "Composition reports EMPTY_MERGED_UNION_TYPE when every member type of a merged union type is marked as @inaccessible."
---

The merged union type has the member types of all source schemas, and a member type that is marked with `@inaccessible` in any source schema is removed from it. Composition reports a union type that has no member type left, unless the union type itself is marked with `@inaccessible`.

# Example

The Accounts source schema hides `User` and the Catalog source schema hides `Product`, so no member type of `SearchResult` is accessible. Both source schemas mark the field `id` of both types as `@shareable` and define a query field that returns a scalar.

```graphql
# Source schema: Accounts
type Query {
  search: [SearchResult]
  userCount: Int
}

union SearchResult = User | Product

type User @inaccessible {
  id: ID! @shareable
}

type Product {
  id: ID! @shareable
}
```

```graphql
# Source schema: Catalog
type Query {
  searchProducts: [SearchResult]
  productCount: Int
}

union SearchResult = User | Product

type User {
  id: ID! @shareable
}

type Product @inaccessible {
  id: ID! @shareable
}
```

Composition reports:

```text
The merged union type 'SearchResult' is empty.
```

# Fix

Remove `@inaccessible` from `Product` in the Catalog source schema, so that the merged union type has one accessible member type. If no source schema needs the union type, remove it together with the fields that return it.

```graphql
# Source schema: Catalog
type Query {
  searchProducts: [SearchResult]
  productCount: Int
}

union SearchResult = User | Product

type User {
  id: ID! @shareable
}

type Product {
  id: ID! @shareable
}
```

# See also

- [Schema Exposure and Evolution](../schema-exposure-and-evolution.md)
- [Specification: Empty Merged Union Type](https://graphql.github.io/graphql-federation-spec/draft/#sec-Empty-Merged-Union-Type)
