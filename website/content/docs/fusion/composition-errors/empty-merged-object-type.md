---
title: "EMPTY_MERGED_OBJECT_TYPE"
description: "Composition reports EMPTY_MERGED_OBJECT_TYPE when every field of a merged object type is marked as @inaccessible."
---

The merged object type has the fields of all source schemas, and a field that is marked with `@inaccessible` in any source schema is removed from it. Composition reports an object type that has no field left, unless the type itself is marked with `@inaccessible`. The root operation types are not checked by this rule.

# Example

The Catalog source schema hides `name` and the Reviews source schema hides `registered`, so no field of `Author` is accessible. Both source schemas mark the fields as `@shareable` and define a query field that returns a scalar.

```graphql
# Source schema: Catalog
type Query {
  authors: [Author]
  authorCount: Int
}

type Author {
  name: String @shareable @inaccessible
  registered: Boolean @shareable
}
```

```graphql
# Source schema: Reviews
type Query {
  reviewers: [Author]
  reviewCount: Int
}

type Author {
  name: String @shareable
  registered: Boolean @shareable @inaccessible
}
```

Composition reports:

```text
The merged object type 'Author' is empty.
```

# Fix

Remove `@inaccessible` from `registered` in the Reviews source schema, so that the merged object type has one accessible field. If no source schema needs the object type, remove it together with the fields that return it.

```graphql
# Source schema: Reviews
type Query {
  reviewers: [Author]
  reviewCount: Int
}

type Author {
  name: String @shareable
  registered: Boolean @shareable
}
```

# Types that every source schema marks as internal

When every source schema marks an object type with `@internal` and a field that is not internal returns it, the composed schema holds an empty placeholder for the type, and composition reports this code next to [`REFERENCE_TO_INTERNAL_TYPE`](./reference-to-internal-type.md). Fix it as described for [`REFERENCE_TO_INTERNAL_TYPE`](./reference-to-internal-type.md).

# See also

- [Schema Exposure and Evolution](../schema-exposure-and-evolution.md)
- [Specification: Empty Merged Object Type](https://graphql.github.io/graphql-federation-spec/draft/#sec-Empty-Merged-Object-Type)
