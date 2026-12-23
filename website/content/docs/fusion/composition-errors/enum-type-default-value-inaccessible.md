---
title: "ENUM_TYPE_DEFAULT_VALUE_INACCESSIBLE"
description: "Composition reports ENUM_TYPE_DEFAULT_VALUE_INACCESSIBLE when the default value of an argument or an input field references an enum value that is marked as @inaccessible."
---

A default value of an argument or an input field that is exposed in the composed schema cannot name an enum value that `@inaccessible` hides. Composition checks the enum values in the default value itself, in the items of a list default value and in the fields of an input object default value, and reports each argument or input field with one message.

# Example

The Reviews source schema hides the enum value `PENDING` and uses it as the default of the argument `Query.reviews(status:)` and of the input field `ReviewFilter.status`.

```graphql
# Source schema: Reviews
type Query {
  reviews(status: ReviewStatus = PENDING, filter: ReviewFilter): [Review]
}

type Review {
  id: ID!
  status: ReviewStatus
}

input ReviewFilter {
  status: ReviewStatus = PENDING
}

enum ReviewStatus {
  PENDING @inaccessible
  PUBLISHED
}
```

Composition reports:

```text
The default value of 'Query.reviews(status:)' references the inaccessible enum value 'ReviewStatus.PENDING'.
The default value of 'ReviewFilter.status' references the inaccessible enum value 'ReviewStatus.PENDING'.
```

# Fix

Remove `@inaccessible` from `PENDING`. To keep the value hidden, change both defaults to an accessible value such as `PUBLISHED` instead.

```graphql
# Source schema: Reviews
type Query {
  reviews(status: ReviewStatus = PENDING, filter: ReviewFilter): [Review]
}

type Review {
  id: ID!
  status: ReviewStatus
}

input ReviewFilter {
  status: ReviewStatus = PENDING
}

enum ReviewStatus {
  PENDING
  PUBLISHED
}
```

# See also

- [Schema Exposure and Evolution](../schema-exposure-and-evolution.md)
- [Specification: Enum Type Default Value Inaccessible](https://graphql.github.io/graphql-federation-spec/draft/#sec-Enum-Type-Default-Value-Inaccessible)
