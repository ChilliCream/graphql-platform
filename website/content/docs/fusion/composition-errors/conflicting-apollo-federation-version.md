---
title: "CONFLICTING_APOLLO_FEDERATION_VERSION"
description: "Composition reports CONFLICTING_APOLLO_FEDERATION_VERSION when the settings of a source schema select Apollo Federation v1 and its SDL links the Apollo Federation specification."
---

The `version` of the `apolloFederationSupport` setting in the source schema settings selects Apollo Federation v1 with `"1.0"` and Apollo Federation v2 with `"2.0"`. Composition reports this error once for every source schema whose settings select v1 and whose SDL has an `@link` that references the Apollo Federation specification.

# Example

The settings of the Reviews source schema select Apollo Federation v1, and its SDL links Apollo Federation v2.6.

```json
{
  "name": "Reviews",
  "transports": {
    "http": {
      "url": "https://reviews.example.com/graphql"
    }
  },
  "extensions": {
    "chillicream": {
      "apolloFederationSupport": {
        "version": "1.0"
      }
    }
  }
}
```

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

Composition reports:

```text
Source schema 'Reviews' cannot enable Apollo Federation v1 support because it links to the Apollo Federation specification.
```

# Fix

The SDL of the Reviews source schema links Apollo Federation v2.6, so the settings select version 2. Removing the `apolloFederationSupport` setting instead also composes the example without diagnostics.

```json
{
  "name": "Reviews",
  "transports": {
    "http": {
      "url": "https://reviews.example.com/graphql"
    }
  },
  "extensions": {
    "chillicream": {
      "apolloFederationSupport": {
        "version": "2.0"
      }
    }
  }
}
```

# See also

- [Apollo Federation Connector](../connectors/apollofederation.md)
