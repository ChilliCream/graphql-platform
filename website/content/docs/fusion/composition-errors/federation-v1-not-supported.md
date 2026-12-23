---
title: "FEDERATION_V1_NOT_SUPPORTED"
description: "Composition reports FEDERATION_V1_NOT_SUPPORTED when the url of the @link that references the Apollo Federation specification has no version."
---

Composition reads the version of the Apollo Federation specification from the last path segment of the `url` of the `@link` that references it, for example `v2.6`. It reports this error when no such `@link` has a version, that is, when the `url` ends in `/`. A `url` such as `https://specs.apollo.dev/federation/v1.0` has a version and is not reported.

# Example

The `@link` of the Reviews source schema references the Apollo Federation specification without a version.

```graphql
# Source schema: Reviews
extend schema
  @link(url: "https://specs.apollo.dev/federation/", import: ["@key"])

type Query {
  reviewById(id: ID!): Review
}

type Review @key(fields: "id") {
  id: ID!
  body: String
}
```

Composition reports:

```text
Federation v1 is not supported.
```

# Fix

Add the version to the `url` of the `@link`.

```graphql
# Source schema: Reviews
extend schema
  @link(url: "https://specs.apollo.dev/federation/v2.6", import: ["@key"])

type Query {
  reviewById(id: ID!): Review
}

type Review @key(fields: "id") {
  id: ID!
  body: String
}
```

Alternatively, remove the `@link` and mark `Query.reviewById` with `@lookup`, which makes the source schema a native Fusion source schema.

# See also

- [Apollo Federation Connector](../connectors/apollofederation.md)
