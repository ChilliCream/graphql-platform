---
title: "INPUT_FIELD_NOT_SHARED"
description: "Composition reports the warning INPUT_FIELD_NOT_SHARED when an optional input field is not defined in every source schema that defines the input type."
---

Input types are merged by intersection: the composite schema keeps an optional input field only when every source schema that defines the input type defines it. This diagnostic is a warning: composition succeeds and reports it for each source schema that lacks an optional field that another source schema defines. A required field is reported as [`INPUT_WITH_MISSING_REQUIRED_FIELDS`](./input-with-missing-required-fields.md) instead.

# Example

The Catalog source schema defines the field `minPrice` on `ProductFilter`, and the Search source schema defines the input type without it.

```graphql
# Source schema: Catalog
type Query {
  productCount(filter: ProductFilter): Int
}

input ProductFilter {
  limit: Int
  minPrice: Float
}
```

```graphql
# Source schema: Search
type Query {
  searchHitCount(filter: ProductFilter): Int
}

input ProductFilter {
  limit: Int
}
```

Composition reports:

```text
The input field 'ProductFilter.minPrice' is not defined in schema 'Search' and is removed from the composite schema.
```

# Fix

Define the field `minPrice` on `ProductFilter` in the Search source schema. To remove the field from the composite schema on purpose, remove it from the Catalog source schema instead.

```graphql
# Source schema: Search
type Query {
  searchHitCount(filter: ProductFilter): Int
}

input ProductFilter {
  limit: Int
  minPrice: Float
}
```

# See also

- [Composition](../composition.md)
