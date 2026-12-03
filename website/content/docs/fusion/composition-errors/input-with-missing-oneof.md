---
title: "INPUT_WITH_MISSING_ONEOF"
description: "Composition reports INPUT_WITH_MISSING_ONEOF when an input type is annotated with @oneOf in one source schema and not in another."
---

When one source schema annotates an input type with `@oneOf`, every source schema that defines the input type must annotate it with `@oneOf`. Composition reports each definition that lacks the directive.

# Example

The Catalog source schema annotates `ProductBy` with `@oneOf`, and the Search source schema defines the same input type without it.

```graphql
# Source schema: Catalog
type Query {
  productName(by: ProductBy): String
}

input ProductBy @oneOf {
  id: ID
  sku: String
}
```

```graphql
# Source schema: Search
type Query {
  productScore(by: ProductBy): Float
}

input ProductBy {
  id: ID
  sku: String
}
```

Composition reports:

```text
The input type 'ProductBy' in schema 'Search' must be annotated with the '@oneOf` directive, since the same type has been annotated with it in schema 'Catalog'.
```

# Fix

Annotate `ProductBy` in the Search source schema with `@oneOf`. To drop the constraint, remove `@oneOf` from the Catalog source schema instead.

```graphql
# Source schema: Search
type Query {
  productScore(by: ProductBy): Float
}

input ProductBy @oneOf {
  id: ID
  sku: String
}
```

# See also

- [Composition](../composition.md)
