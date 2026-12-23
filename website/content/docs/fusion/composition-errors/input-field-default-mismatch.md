---
title: "INPUT_FIELD_DEFAULT_MISMATCH"
description: "Composition reports INPUT_FIELD_DEFAULT_MISMATCH when an input field has different default values in two source schemas."
---

An input field that more than one source schema defines must declare the same default value in each of them. Composition reports this error for each pair of consecutive definitions that declare different default values.

# Example

The Catalog source schema declares the default value `10` for `ProductFilter.limit`, and the Search source schema declares `20`.

```graphql
# Source schema: Catalog
type Query {
  productCount(filter: ProductFilter): Int
}

input ProductFilter {
  limit: Int = 10
}
```

```graphql
# Source schema: Search
type Query {
  searchHitCount(filter: ProductFilter): Int
}

input ProductFilter {
  limit: Int = 20
}
```

Composition reports:

```text
The default value '10' of input field 'ProductFilter.limit' in schema 'Catalog' differs from the default value of '20' in schema 'Search'.
```

# Fix

Declare the default value `10` in the Search source schema as well. To use `20`, change the Catalog source schema instead.

```graphql
# Source schema: Search
type Query {
  searchHitCount(filter: ProductFilter): Int
}

input ProductFilter {
  limit: Int = 10
}
```

# See also

- [Composition](../composition.md)
- [Specification: Input Field Default Mismatch](https://graphql.github.io/graphql-federation-spec/draft/#sec-Input-Field-Default-Mismatch)
