---
title: "OPT_IN_FEATURE_STABILITY_MISMATCH"
description: "Composition reports OPT_IN_FEATURE_STABILITY_MISMATCH when source schemas declare different stability values for the same opt-in feature."
---

Every source schema that declares an opt-in feature with `@optInFeatureStability` must use the same `stability` string for it. Composition compares the declarations of a feature in the order of the source schemas and reports each pair of neighboring declarations that differ.

# Example

The Products source schema declares the feature `experimentalPricing` as `experimental`, the Reviews source schema declares it as `preview`. Both source schemas define the directive `@optInFeatureStability`.

```graphql
# Source schema: Products
schema
  @optInFeatureStability(
    feature: "experimentalPricing"
    stability: "experimental"
  ) {
  query: Query
}

type Query {
  productById(id: ID!): Product @lookup
}

type Product @key(fields: "id") {
  id: ID!
  name: String
}

directive @optInFeatureStability(
  feature: String!
  stability: String!
) repeatable on SCHEMA
```

```graphql
# Source schema: Reviews
schema
  @optInFeatureStability(feature: "experimentalPricing", stability: "preview") {
  query: Query
}

type Query {
  reviewById(id: ID!): Review @lookup
}

type Review @key(fields: "id") {
  id: ID!
  score: Int
}

directive @optInFeatureStability(
  feature: String!
  stability: String!
) repeatable on SCHEMA
```

Composition reports:

```text
The opt-in feature 'experimentalPricing' has a different stability in schema 'Products' (experimental) than it does in schema 'Reviews' (preview).
```

# Fix

Use the same stability string in every source schema that declares the feature. In a HotChocolate source schema, set it with `OptInFeatureStability("experimentalPricing", "experimental")`. Here the Reviews source schema changes to `experimental`.

```graphql
# Source schema: Reviews
schema
  @optInFeatureStability(
    feature: "experimentalPricing"
    stability: "experimental"
  ) {
  query: Query
}

type Query {
  reviewById(id: ID!): Review @lookup
}

type Review @key(fields: "id") {
  id: ID!
  score: Int
}

directive @optInFeatureStability(
  feature: String!
  stability: String!
) repeatable on SCHEMA
```

# See also

- [Schema Exposure and Evolution](../schema-exposure-and-evolution.md)
