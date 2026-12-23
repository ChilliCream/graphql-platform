---
title: "POLICY_ON_INTERFACE_OBJECT"
description: "Composition reports POLICY_ON_INTERFACE_OBJECT when a type that is annotated with @interfaceObject is also annotated with @authenticated, @requiresScopes or @policy."
---

`@authenticated` requires an authenticated client, `@requiresScopes` requires a group of granted scopes, and `@policy` requires a group of satisfied policies. These directives are not accepted on a type that is annotated with `@interfaceObject`. Composition reports this error for each of the three directives on such a type.

# Example

The Reviews source schema marks the stand-in `Media` with all three directives. The Catalog source schema defines the interface `Media`.

```graphql
# Source schema: Catalog
type Query {
  mediaById(id: ID!): Media @lookup
}

interface Media @key(fields: "id") {
  id: ID!
  title: String!
}
```

```graphql
# Source schema: Reviews
type Query {
  mediaByKey(id: ID!): Media @lookup @internal
}

type Media
  @interfaceObject
  @key(fields: "id")
  @authenticated
  @requiresScopes(scopes: [["reviews:read"]])
  @policy(policies: [["moderation"]]) {
  id: ID!
  reviews: [String!]!
}
```

Composition reports:

```text
The @interfaceObject type 'Media' in schema 'Reviews' cannot be annotated with '@authenticated'. Annotate its fields instead.
The @interfaceObject type 'Media' in schema 'Reviews' cannot be annotated with '@requiresScopes'. Annotate its fields instead.
The @interfaceObject type 'Media' in schema 'Reviews' cannot be annotated with '@policy'. Annotate its fields instead.
```

# Fix

Move the directives from the type onto its fields, here `reviews`. A directive on a field of the stand-in expands onto the matching field of every implementing type. When the Catalog source schema defines an implementing type such as `Book`, composition reports the warning [`POLICY_INHERITED`](./policy-inherited.md) for `Book.reviews`.

```graphql
# Source schema: Reviews
type Query {
  mediaByKey(id: ID!): Media @lookup @internal
}

type Media @interfaceObject @key(fields: "id") {
  id: ID!
  reviews: [String!]!
    @authenticated
    @requiresScopes(scopes: [["reviews:read"]])
    @policy(policies: [["moderation"]])
}
```

# See also

- [Authorization](../authentication-and-authorization.md#authorization)
