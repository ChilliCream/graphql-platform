---
title: "SOURCE_SCHEMA_URL_VARIABLE_UNRESOLVED"
description: "Composition reports the warning SOURCE_SCHEMA_URL_VARIABLE_UNRESOLVED when the url or devUrl of a source schema references a variable that the selected environment does not define."
---

A composition for a local Aspire run resolves the `{{VARIABLE_NAME}}` references in the `devUrl` of a source schema, and in its `url` when the `devUrl` is missing or cannot be resolved, against the variables of the selected environment. This diagnostic is a warning: composition succeeds and falls back instead of failing. A `devUrl` that cannot be resolved falls back to the `url`, and a `url` that cannot be resolved is composed as it is.

# Example

A composition for a local Aspire run includes the Reviews source schema, which does not run in the local AppHost. The `Aspire` environment of its settings defines neither variable that the `url` and the `devUrl` reference.

```json
{
  "name": "Reviews",
  "transports": {
    "http": {
      "url": "{{REVIEWS_URL}}/graphql",
      "devUrl": "{{REVIEWS_DEV_URL}}/graphql"
    }
  },
  "environments": {
    "Aspire": {}
  }
}
```

Composition reports:

```text
The 'devUrl' of the source schema 'Reviews' contains variables that are not defined for the environment 'Aspire'. The 'url' is used instead.
The 'url' of the source schema 'Reviews' contains variables that are not defined for the environment 'Aspire'. The configured value is composed as it is.
```

# Fix

Define the variables in the environment that the composition selects. For a local Aspire run, the environment is `Aspire` unless the composition settings of the AppHost name another one.

```json
{
  "name": "Reviews",
  "transports": {
    "http": {
      "url": "{{REVIEWS_URL}}/graphql",
      "devUrl": "{{REVIEWS_DEV_URL}}/graphql"
    }
  },
  "environments": {
    "Aspire": {
      "REVIEWS_URL": "https://reviews.example.com",
      "REVIEWS_DEV_URL": "http://localhost:5002"
    }
  }
}
```

# When only one message is reported

A `devUrl` that resolves is used without looking at the `url`, so an unresolved variable in the `url` is not reported. When only the `devUrl` cannot be resolved, composition reports the first message and uses the `url`.

# See also

- [What Happens When a Gateway Starts](../local-development.md#what-happens-when-a-gateway-starts)
