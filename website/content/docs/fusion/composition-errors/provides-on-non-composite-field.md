---
title: "PROVIDES_ON_NON_COMPOSITE_FIELD"
description: "Composition reports PROVIDES_ON_NON_COMPOSITE_FIELD when a field that does not return an object, interface or union type has a @provides directive."
---

The `@provides` directive selects fields of the type that the annotated field returns, so the field must return an object, interface or union type, also inside a list or a non-null type. Composition reports this error for each field with `@provides` that returns another type, such as a scalar or an enum.

# Example

The Reviews source schema annotates `Review.body`, which returns `String`, with `@provides`.

```graphql
# Source schema: Reviews
type Query {
  reviewById(id: ID!): Review @lookup
}

type Review @key(fields: "id") {
  id: ID!
  body: String @provides(fields: "length")
}
```

Composition reports:

```text
The field 'Review.body' in schema 'Reviews' includes a @provides directive, but does not return a composite type.
```

# Fix

Remove `@provides`. If the field should provide fields of another type, change the field to return an object type and select the external fields of that type.

```graphql
# Source schema: Reviews
type Query {
  reviewById(id: ID!): Review @lookup
}

type Review @key(fields: "id") {
  id: ID!
  body: String
}
```

# See also

- [Declaring Contextually Available Fields](../data-requirements-and-mapping.md#declaring-contextually-available-fields)
- [Specification: Provides on Non-Composite Field](https://graphql.github.io/graphql-federation-spec/draft/#sec-Provides-on-Non-Composite-Field)
