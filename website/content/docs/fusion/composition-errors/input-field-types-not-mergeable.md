---
title: "INPUT_FIELD_TYPES_NOT_MERGEABLE"
description: "Composition reports INPUT_FIELD_TYPES_NOT_MERGEABLE when an input field has a different type in two source schemas."
---

An input field that more than one source schema defines must have the same named type and the same list structure in each of them. A difference in nullability alone is not reported.

# Example

The Catalog source schema declares `ProductFilter.limit` as `Int`, and the Search source schema declares it as `String`.

```graphql
# Source schema: Catalog
type Query {
  productCount(filter: ProductFilter): Int
}

input ProductFilter {
  limit: Int
}
```

```graphql
# Source schema: Search
type Query {
  searchHitCount(filter: ProductFilter): Int
}

input ProductFilter {
  limit: String
}
```

Composition reports:

```text
The input field 'ProductFilter.limit' has a different type shape in schema 'Catalog' than it does in schema 'Search'.
```

# Fix

Change the type of `ProductFilter.limit` in the Search source schema to `Int`. To use `String` instead, change it in the Catalog source schema.

```graphql
# Source schema: Search
type Query {
  searchHitCount(filter: ProductFilter): Int
}

input ProductFilter {
  limit: Int
}
```

# See also

- [Composition](../composition.md)
- [Specification: Input Field Types Mergeable](https://graphql.github.io/graphql-federation-spec/draft/#sec-Input-Field-Types-mergeable)
