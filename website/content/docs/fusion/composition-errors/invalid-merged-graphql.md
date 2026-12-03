---
title: "INVALID_MERGED_GRAPHQL"
description: "Composition reports INVALID_MERGED_GRAPHQL when the merged schema breaks a GraphQL type system rule that every source schema satisfies on its own."
---

After merging, composition validates the composed schema as a single GraphQL schema. It reports this error when merging produces input types, default values or deprecations that break a rule of the GraphQL type system, even though each source schema is valid.

# Example

The Catalog source schema deprecates the optional field `ProductFilter.limit`, and the Search source schema declares the same field as `Int!`. The merged field is required and deprecated.

```graphql
# Source schema: Catalog
type Query {
  productCount(filter: ProductFilter): Int
}

input ProductFilter {
  limit: Int @deprecated(reason: "Use first.")
}
```

```graphql
# Source schema: Search
type Query {
  searchHitCount(filter: ProductFilter): Int
}

input ProductFilter {
  limit: Int!
}
```

Composition reports:

```text
In the composed schema: The required Input Object field 'ProductFilter.limit' cannot be deprecated.
```

# Fix

Declare `ProductFilter.limit` as `Int` in the Search source schema. To keep the field required, remove the deprecation from the Catalog source schema instead.

```graphql
# Source schema: Search
type Query {
  searchHitCount(filter: ProductFilter): Int
}

input ProductFilter {
  limit: Int
}
```

# Findings

The message ends with the message of the validation that failed. The `schemaValidation` extension of the entry holds the code of that validation and its extensions, such as the reference to the GraphQL specification. Composition reports these findings:

- An input object that cannot be provided a finite value, because it references itself through non-null fields.
- Default values that form a cycle.
- A default value that does not match the merged type or that names an input field that is inaccessible.
- A deprecated argument or input field that merging makes required.

To resolve a finding, change the source schemas until the merged types, default values and deprecations agree.

# See also

- [Composition](../composition.md)
- [Specification: Invalid Merged GraphQL](https://graphql.github.io/graphql-federation-spec/draft/#sec-Invalid-Merged-GraphQL)
