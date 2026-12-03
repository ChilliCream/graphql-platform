---
title: "INPUT_WITH_MISSING_REQUIRED_FIELDS"
description: "Composition reports INPUT_WITH_MISSING_REQUIRED_FIELDS when a source schema defines an input type without a field that another source schema requires."
---

Input types are merged by intersection. A required (non-null) input field of one source schema must be defined in every source schema that defines the input type. The field must have the same type shape in each of them. Composition reports each definition of the input type that lacks the field.

# Example

The Catalog source schema requires the field `limit` on `ProductFilter`, and the Search source schema defines the input type without it.

```graphql
# Source schema: Catalog
type Query {
  productCount(filter: ProductFilter): Int
}

input ProductFilter {
  limit: Int!
  offset: Int
}
```

```graphql
# Source schema: Search
type Query {
  searchHitCount(filter: ProductFilter): Int
}

input ProductFilter {
  offset: Int
}
```

Composition reports:

```text
The input type 'ProductFilter' in schema 'Search' must define the required field 'limit'.
```

# Fix

Define the required field `limit` on `ProductFilter` in the Search source schema. To make the field optional everywhere, declare it as `Int` in the Catalog source schema instead.

```graphql
# Source schema: Search
type Query {
  searchHitCount(filter: ProductFilter): Int
}

input ProductFilter {
  limit: Int!
  offset: Int
}
```

# See also

- [Composition](../composition.md)
- [Specification: Input With Missing Required Fields](https://graphql.github.io/graphql-federation-spec/draft/#sec-Input-With-Missing-Required-Fields)
