---
title: "FEDERATION_V1_DIRECTIVE_NOT_SUPPORTED"
description: "Composition reports FEDERATION_V1_DIRECTIVE_NOT_SUPPORTED when a source schema with Apollo Federation v1 support applies an Apollo Federation directive at a location or with arguments that Fusion does not support."
---

Composition checks every application of `@key`, `@extends`, `@external`, `@requires`, `@provides` and `@tag` in a source schema whose settings select Apollo Federation v1 with the `apolloFederationSupport` version `"1.0"`. It reports this error for each application that is at a location, or has arguments, that the table below does not allow. An application that violates both is reported twice, once with each message.

# Example

The settings of the Reviews source schema select Apollo Federation v1.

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

The SDL of the Reviews source schema applies `@key` with the argument `resolvable` and applies `@external` to a type.

```graphql
# Source schema: Reviews
scalar _Any
scalar _FieldSet

type _Service {
  sdl: String
}

union _Entity = Review

type Query {
  reviewById(id: ID!): Review
  _entities(representations: [_Any!]!): [_Entity]!
  _service: _Service!
}

type Review @key(fields: "id", resolvable: false) @extends @external {
  id: ID! @external
  body: String
}
```

Composition reports:

```text
Apollo Federation v1 source schema 'Reviews' applies '@key' to 'Review' with invalid arguments. Expected the required 'fields' argument only.
Apollo Federation v1 source schema 'Reviews' applies '@external' at unsupported location 'Review'.
```

# Fix

Remove the argument `resolvable` from `@key` and remove `@external` from the type `Review`.

```graphql
# Source schema: Reviews
scalar _Any
scalar _FieldSet

type _Service {
  sdl: String
}

union _Entity = Review

type Query {
  reviewById(id: ID!): Review
  _entities(representations: [_Any!]!): [_Entity]!
  _service: _Service!
}

type Review @key(fields: "id") @extends {
  id: ID! @external
  body: String
}
```

# Allowed locations and arguments

| Directive   | Locations                                                                                                                       | Arguments     |
| ----------- | ------------------------------------------------------------------------------------------------------------------------------- | ------------- |
| `@key`      | Object, interface                                                                                                               | `fields` only |
| `@extends`  | Object, interface                                                                                                               | None          |
| `@external` | Field definition                                                                                                                | None          |
| `@requires` | Field definition                                                                                                                | `fields` only |
| `@provides` | Field definition                                                                                                                | `fields` only |
| `@tag`      | Field definition, object, interface, union, argument definition, scalar, enum, enum value, input object, input field definition | `name` only   |

Both messages name the member that carries the directive, for example `Review.body` for a field. A directive that is applied to the schema is reported with the member `schema`.

# See also

- [Apollo Federation Connector](../connectors/apollofederation.md)
