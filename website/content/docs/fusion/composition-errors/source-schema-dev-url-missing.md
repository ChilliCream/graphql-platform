---
title: "SOURCE_SCHEMA_DEV_URL_MISSING"
description: "Composition reports the warning SOURCE_SCHEMA_DEV_URL_MISSING when a composition for a local Aspire run finds no devUrl on the HTTP transport of a source schema that does not run in the local AppHost."
---

A composition for a local Aspire run reaches a source schema that does not run in the local AppHost at its `devUrl`, and falls back to its `url` when there is none. This diagnostic is a warning: composition succeeds and the composed configuration carries the `url`, which might not be reachable from the development machine. Neither `nitro fusion compose` nor `nitro fusion publish` reports it.

# Example

A composition for a local Aspire run includes the Reviews source schema, which does not run in the local AppHost. Its HTTP transport defines a `url` and no `devUrl`.

```json
{
  "name": "Reviews",
  "transports": {
    "http": {
      "url": "https://reviews.example.com/graphql"
    }
  }
}
```

Composition reports:

```text
The source schema 'Reviews' does not specify a 'devUrl' for its HTTP transport. The composed configuration uses its 'url', which might not be reachable from the local development environment.
```

# Fix

Add a `devUrl` to the HTTP transport with a URL that the development machine can reach.

```json
{
  "name": "Reviews",
  "transports": {
    "http": {
      "url": "https://reviews.example.com/graphql",
      "devUrl": "http://localhost:5002/graphql"
    }
  }
}
```

# What counts as missing

A `devUrl` that is empty or contains only whitespace counts as not defined. A WebSocket transport without a `devUrl` is not reported, and neither is an HTTP transport without a `url`. A source schema that runs in the local AppHost and has an allocated HTTP endpoint is reached at that endpoint and is not reported.

# See also

- [What Happens When a Gateway Starts](../local-development.md#what-happens-when-a-gateway-starts)
