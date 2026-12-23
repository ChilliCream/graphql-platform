---
title: "FEDERATION_DIRECTIVE_NOT_SUPPORTED"
description: "Composition reports FEDERATION_DIRECTIVE_NOT_SUPPORTED when a source schema that links the Apollo Federation specification defines a directive that Fusion does not support."
---

Composition checks every source schema that links the Apollo Federation specification with `@link` for directive definitions that Fusion does not support. The only such directive is `@composeDirective`. Composition reports this error once for every unsupported directive that the source schema defines.

# Example

The Accounts source schema links Apollo Federation v2.6, defines `@composeDirective` and applies it to the schema.

```graphql
# Source schema: Accounts
extend schema
  @link(
    url: "https://specs.apollo.dev/federation/v2.6"
    import: ["@key", "@composeDirective"]
  )
  @composeDirective(name: "@auth")

directive @composeDirective(name: String!) repeatable on SCHEMA

directive @auth on FIELD_DEFINITION

type Query {
  me: User
}

type User @key(fields: "id") {
  id: ID!
  name: String @auth
}
```

Composition reports:

```text
The '@composeDirective' directive is not supported.
```

# Fix

Remove `@composeDirective` from the source schema: its definition, its application on the schema and its entry in the `@link` import.

```graphql
# Source schema: Accounts
extend schema
  @link(url: "https://specs.apollo.dev/federation/v2.6", import: ["@key"])

directive @auth on FIELD_DEFINITION

type Query {
  me: User
}

type User @key(fields: "id") {
  id: ID!
  name: String @auth
}
```

# See also

- [Apollo Federation Connector](../connectors/apollofederation.md)
