---
title: "INPUT_WITH_MISSING_REQUIRED_FIELDS"
description: "Composition reports INPUT_WITH_MISSING_REQUIRED_FIELDS when a source schema defines an input type without a field that another source schema requires."
---

Input types are merged by intersection. A required (non-null) input field of one source schema must be defined in every source schema that defines the input type. Composition reports each definition of the input type that lacks the field. A field that is defined with a different named type or list structure is reported as [`INPUT_FIELD_TYPES_NOT_MERGEABLE`](./input-field-types-not-mergeable.md) instead.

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

Define the required field `limit` on `ProductFilter` in the Search source schema. If the Catalog source schema declares the field as the nullable `Int` instead, composition succeeds, removes the field from the composite schema, and reports the warning [`INPUT_FIELD_NOT_SHARED`](./input-field-not-shared.md).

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
